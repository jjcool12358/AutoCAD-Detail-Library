using CadDetailLibrary.Compat;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Internal;
using Autodesk.AutoCAD.Runtime;
using CadDetailLibrary.Models;
using CadDetailLibrary.Services;
using CadDetailLibrary.UI;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadDetailLibrary.Commands;

public sealed class LibraryCommands
{
    private static LibraryManagerForm? _form;
    private static BatchCapturePreviewForm? _batchForm;

    internal static LibraryInsertRequest? PendingInsertRequest { get; set; }
    internal static string? PendingCaptureDir { get; set; }
    internal static string? PendingBatchCaptureDir { get; set; }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [CommandMethod("CTLIB", CommandFlags.Modal)]
    public void OpenLibraryManager()
    {
        if (_form is not null && !_form.IsDisposed)
        {
            BringFormToFront(_form);
            return;
        }

        LibraryRepository repo = CreateRepository(out LibrarySettings settings);
        _form = new LibraryManagerForm(repo, settings);
        _form.FormClosed += (_, _) => _form = null;
        // 不使用 ShowModelessDialog，避免绑定 Owner 后无法 SendToBack 到 CAD 窗口之后
        _form.Show();
        BringFormToFront(_form);
    }

    [CommandMethod("_CTLIB_INSERT", CommandFlags.Modal)]
    public void ExecutePendingInsert()
    {
        LibraryInsertRequest? request = PendingInsertRequest;
        PendingInsertRequest = null;
        if (request is null)
        {
            return;
        }

        Document? doc = AcadApplication.DocumentManager.MdiActiveDocument;
        if (doc is null)
        {
            return;
        }

        Utils.SetFocusToDwgView();
        LibraryCadBridge.InsertDetail(doc, request, out string message);
        doc.Editor.WriteMessage($"\n{message}");
    }

    [CommandMethod("_CTLIB_ADD", CommandFlags.Modal)]
    public void ExecutePendingSingleCapture()
    {
        string? targetDir = PendingCaptureDir;
        PendingCaptureDir = null;

        Document? doc = AcadApplication.DocumentManager.MdiActiveDocument;
        if (doc is null)
        {
            return;
        }

        LibraryRepository repo = GetActiveOrCreateRepository(out _);
        string resolvedDir = !string.IsNullOrWhiteSpace(targetDir) && repo.IsWritableTarget(targetDir)
            ? targetDir
            : repo.UserRootPath;

        bool ok = LibraryCadBridge.CaptureSingleToLibrary(
            doc,
            repo,
            resolvedDir,
            (defaultName, dir) =>
            {
                using var dlg = new SingleCaptureConfirmDialog(repo, defaultName, dir);
                return dlg.ShowDialog(new AcadWindowOwner()) == DialogResult.OK
                    ? dlg.Result
                    : null;
            },
            selectedIds => OpenBatchCaptureWindow(doc, selectedIds, repo, resolvedDir),
            out string? savedPath,
            out string message);

        doc.Editor.WriteMessage($"\n{message}");
        if (ok && !string.IsNullOrWhiteSpace(savedPath) && _form is not null && !_form.IsDisposed)
        {
            _form.BeginInvoke(new Action(() =>
            {
                _form.NotifyItemAdded(savedPath);
                BringFormToFront(_form);
            }));
        }
    }

    [CommandMethod("_CTLIB_BATCH_ADD", CommandFlags.Modal)]
    public void ExecutePendingBatchCapture()
    {
        string? targetDir = PendingBatchCaptureDir;
        PendingBatchCaptureDir = null;

        Document? doc = AcadApplication.DocumentManager.MdiActiveDocument;
        if (doc is null)
        {
            return;
        }

        if (!LibraryCadBridge.SelectEntitiesForBatch(doc, out ObjectId[] selectedIds))
        {
            doc.Editor.WriteMessage("\n已取消批量拆分入库。");
            return;
        }

        LibraryRepository repo = GetActiveOrCreateRepository(out _);
        string resolvedDir = !string.IsNullOrWhiteSpace(targetDir) && repo.IsWritableTarget(targetDir)
            ? targetDir
            : repo.UserRootPath;

        OpenBatchCaptureWindow(doc, selectedIds, repo, resolvedDir);
    }

    internal static void TriggerInsertFromUi(LibraryInsertRequest request)
    {
        Document? doc = AcadApplication.DocumentManager.MdiActiveDocument;
        if (doc is null)
        {
            MessageBox.Show("当前没有打开的 CAD 图纸。", "图库管理");
            return;
        }

        PendingInsertRequest = request;
        BringAutoCadToFront();
        doc.SendStringToExecute("_CTLIB_INSERT ", true, false, false);
    }

    internal static void TriggerSingleCaptureFromUi(string targetCategoryDir)
    {
        Document? doc = AcadApplication.DocumentManager.MdiActiveDocument;
        if (doc is null)
        {
            MessageBox.Show("当前没有打开的 CAD 图纸。", "图库管理");
            return;
        }

        PendingCaptureDir = targetCategoryDir;
        BringAutoCadToFront();
        doc.SendStringToExecute("_CTLIB_ADD ", true, false, false);
    }

    internal static void TriggerBatchCaptureFromUi(string targetCategoryDir)
    {
        Document? doc = AcadApplication.DocumentManager.MdiActiveDocument;
        if (doc is null)
        {
            MessageBox.Show("当前没有打开的 CAD 图纸。", "图库管理");
            return;
        }

        PendingBatchCaptureDir = targetCategoryDir;
        BringAutoCadToFront();
        doc.SendStringToExecute("_CTLIB_BATCH_ADD ", true, false, false);
    }

    private static void BringAutoCadToFront()
    {
        try
        {
            if (_form is not null && !_form.IsDisposed)
            {
                _form.SendToBack();
            }

            IntPtr acadHwnd = AcadApplication.MainWindow?.Handle ?? IntPtr.Zero;
            if (acadHwnd != IntPtr.Zero)
            {
                SetForegroundWindow(acadHwnd);
            }

            Utils.SetFocusToDwgView();
        }
        catch
        {
        }
    }

    private static void BringFormToFront(Form form)
    {
        try
        {
            if (form.WindowState == FormWindowState.Minimized)
            {
                form.WindowState = FormWindowState.Normal;
            }

            form.BringToFront();
            form.Activate();
            SetForegroundWindow(form.Handle);
        }
        catch
        {
        }
    }

    private static void OpenBatchCaptureWindow(
        Document doc,
        ObjectId[] selectedIds,
        LibraryRepository repo,
        string defaultCategoryDir)
    {
        if (_batchForm is not null && !_batchForm.IsDisposed)
        {
            _batchForm.Close();
            _batchForm = null;
        }

        _batchForm = new BatchCapturePreviewForm(
            doc,
            selectedIds,
            repo,
            defaultCategoryDir,
            (savedPaths, fallbackDir) =>
            {
                if (_form is not null && !_form.IsDisposed)
                {
                    _form.BeginInvoke(new Action(() =>
                    {
                        if (savedPaths.Count > 0)
                        {
                            _form.NotifyItemsAdded(savedPaths);
                        }
                        else
                        {
                            _form.ReloadFromDisk(fallbackDir);
                        }

                        BringFormToFront(_form);
                    }));
                }
            });
        _batchForm.FormClosed += (_, _) => _batchForm = null;
        AcadApplication.ShowModelessDialog(_batchForm);
        doc.Editor.WriteMessage("\n[CTLIB] 已打开批量拆分入库窗口：可直接滚轮缩放或拖动范围框夹点，调完点【重新识别】。");
    }

    private static LibraryRepository GetActiveOrCreateRepository(out LibrarySettings settings)
    {
        if (_form is not null && !_form.IsDisposed)
        {
            settings = LibrarySettingsStore.Load(Assembly.GetExecutingAssembly().Location);
            return _form.Repository;
        }

        return CreateRepository(out settings);
    }

    private static LibraryRepository CreateRepository(out LibrarySettings settings)
    {
        string asmLocation = Assembly.GetExecutingAssembly().Location;
        string builtinPath = LibraryPathHelper.GetDefaultBuiltinLibraryPath(asmLocation);
        settings = LibrarySettingsStore.Load(asmLocation);
        string userPath = string.IsNullOrWhiteSpace(settings.UserLibraryPath)
            ? LibraryPathHelper.GetDefaultUserLibraryPath(asmLocation)
            : settings.UserLibraryPath!;

        var repo = new LibraryRepository(builtinPath, userPath);
        repo.EnsureUserRootExists();
        return repo;
    }

    private sealed class AcadWindowOwner : IWin32Window
    {
        public IntPtr Handle => AcadApplication.MainWindow?.Handle ?? IntPtr.Zero;
    }
}
