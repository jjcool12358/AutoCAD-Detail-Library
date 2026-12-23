using CadDetailLibrary.Compat;
using System.Text;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadDetailLibrary.Models;
using CadDetailLibrary.Services;
using DrawingColor = System.Drawing.Color;
using DrawingFont = System.Drawing.Font;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingSize = System.Drawing.Size;
using FlowDirection = System.Windows.Forms.FlowDirection;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace CadDetailLibrary.UI;

internal sealed class SingleCaptureConfirmDialog : Form
{
    private readonly LibraryRepository _repo;
    private readonly TextBox _nameBox = new();
    private readonly ComboBox _categoryBox = new();
    private readonly Button _newCategoryBtn = new();
    private readonly Panel _conflictPanel = new();
    private readonly RadioButton _renameRadio = new();
    private readonly RadioButton _overwriteRadio = new();
    private readonly Button _okBtn = new();
    private readonly Button _cancelBtn = new();

    internal SingleCaptureConfirmDialog(
        LibraryRepository repo,
        string initialName,
        string initialCategoryDir)
    {
        _repo = repo;

        Text = "单件大样入库确认";
        Font = new DrawingFont("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new DrawingSize(440, 235);

        BuildUi(initialName, initialCategoryDir);
        UpdateConflictState();
    }

    internal SingleCaptureConfirmResult Result => new(
        _nameBox.Text.Trim(),
        (_categoryBox.SelectedItem as CategoryItem)?.FullPath ?? _repo.UserRootPath,
        _conflictPanel.Visible && _overwriteRadio.Checked);

    private void BuildUi(string initialName, string initialCategoryDir)
    {
        var lblName = new Label { Text = "大样名称：", Location = new DrawingPoint(16, 18), AutoSize = true };
        _nameBox.Location = new DrawingPoint(94, 14);
        _nameBox.Width = 324;
        _nameBox.Text = initialName;
        _nameBox.TextChanged += (_, _) => UpdateConflictState();

        var lblCat = new Label { Text = "目标分类：", Location = new DrawingPoint(16, 56), AutoSize = true };
        _categoryBox.Location = new DrawingPoint(94, 52);
        _categoryBox.Width = 242;
        _categoryBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _categoryBox.SelectedIndexChanged += (_, _) => UpdateConflictState();

        _newCategoryBtn.Text = "新建...";
        _newCategoryBtn.Location = new DrawingPoint(344, 51);
        _newCategoryBtn.Size = new DrawingSize(74, 26);
        _newCategoryBtn.Click += (_, _) => CreateCategoryAndSelect();

        _conflictPanel.Location = new DrawingPoint(16, 92);
        _conflictPanel.Size = new DrawingSize(402, 76);
        _conflictPanel.BackColor = DrawingColor.FromArgb(254, 249, 195);
        _conflictPanel.Padding = new Padding(10, 8, 10, 8);
        _conflictPanel.Visible = false;

        var conflictTip = new Label
        {
            Text = "目标分类下已存在同名大样，请选择处理方式：",
            Location = new DrawingPoint(10, 8),
            AutoSize = true,
            ForeColor = DrawingColor.FromArgb(133, 77, 14)
        };
        _renameRadio.Text = "自动追加序号（如 _2），保留原文件";
        _renameRadio.Location = new DrawingPoint(12, 30);
        _renameRadio.AutoSize = true;
        _renameRadio.Checked = true;

        _overwriteRadio.Text = "覆盖原大样";
        _overwriteRadio.Location = new DrawingPoint(12, 52);
        _overwriteRadio.AutoSize = true;

        _conflictPanel.Controls.AddRange([conflictTip, _renameRadio, _overwriteRadio]);

        _okBtn.Text = "确认入库";
        _okBtn.Location = new DrawingPoint(248, 186);
        _okBtn.Size = new DrawingSize(86, 30);
        _okBtn.DialogResult = DialogResult.OK;
        _okBtn.Click += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
            {
                MessageBox.Show(this, "大样名称不能为空。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
            }
        };

        _cancelBtn.Text = "取消";
        _cancelBtn.Location = new DrawingPoint(342, 186);
        _cancelBtn.Size = new DrawingSize(76, 30);
        _cancelBtn.DialogResult = DialogResult.Cancel;

        Controls.AddRange([lblName, _nameBox, lblCat, _categoryBox, _newCategoryBtn, _conflictPanel, _okBtn, _cancelBtn]);
        AcceptButton = _okBtn;
        CancelButton = _cancelBtn;

        ReloadCategories(initialCategoryDir);
        _nameBox.SelectAll();
    }

    private void ReloadCategories(string? selectDir)
    {
        _categoryBox.Items.Clear();
        List<LibraryCategoryOption> options = _repo.GetAllEditableCategoryDirectories(_repo.IsBuiltinMaintenanceMode);
        int selectIdx = 0;
        for (int i = 0; i < options.Count; i++)
        {
            _categoryBox.Items.Add(new CategoryItem(options[i].DisplayPath, options[i].FullPath));
            if (!string.IsNullOrWhiteSpace(selectDir)
                && string.Equals(options[i].FullPath, selectDir, StringComparison.OrdinalIgnoreCase))
            {
                selectIdx = i;
            }
        }
        if (_categoryBox.Items.Count > 0)
        {
            _categoryBox.SelectedIndex = selectIdx;
        }
    }

    private void CreateCategoryAndSelect()
    {
        string parent = (_categoryBox.SelectedItem as CategoryItem)?.FullPath ?? _repo.UserRootPath;
        string? name = LibraryPromptDialog.PromptText(this, "新建分类", "请输入新分类名称：", string.Empty);
        if (string.IsNullOrWhiteSpace(name)) return;

        if (!_repo.CreateCategory(parent, name, out string createdPath, out string error))
        {
            MessageBox.Show(this, error, "新建分类", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReloadCategories(createdPath);
        UpdateConflictState();
    }

    private void UpdateConflictState()
    {
        string clean = LibraryPathHelper.SanitizeName(_nameBox.Text);
        string dir = (_categoryBox.SelectedItem as CategoryItem)?.FullPath ?? _repo.UserRootPath;
        bool exists = !string.IsNullOrWhiteSpace(clean)
            && File.Exists(Path.Combine(dir, $"{clean}.dwg"));
        _conflictPanel.Visible = exists;
    }

    private sealed record CategoryItem(string DisplayPath, string FullPath)
    {
        public override string ToString() => DisplayPath;
    }
}

internal sealed class BatchCapturePreviewForm : Form
{
    private const string PreviewFontStyleName = "_CTLIB_SongTi";

    private readonly Document _doc;
    private readonly ObjectId[] _candidateIds;
    private readonly ObjectId _targetSpaceId;
    private readonly LibraryRepository _repo;
    private readonly Action<List<string>, string> _onImportedCallback;

    private List<DetailClusterItem> _items;
    private List<LibraryCategoryOption> _categoryOptions = [];
    private double _currentTol = DetailClusterEngine.DefaultTolerance;
    private double _lastReclusterTol = DetailClusterEngine.DefaultTolerance;
    private string _defaultCategoryDir;
    private ObjectId _songTiStyleId;
    private int _activeIndex = -1;
    private bool _isBinding;
    private bool _isInternalUpdating;

    private DataGridView _grid = null!;
    private DataGridViewComboBoxColumn _categoryColumn = null!;
    private NumericUpDown _numTol = null!;
    private ComboBox _defaultCategoryBox = null!;
    private Label _lblSummary = null!;

    internal BatchCapturePreviewForm(
        Document doc,
        ObjectId[] candidateIds,
        LibraryRepository repo,
        string defaultCategoryDir,
        Action<List<string>, string> onImportedCallback)
    {
        _doc = doc;
        _candidateIds = candidateIds;
        _repo = repo;
        _defaultCategoryDir = repo.IsWritableTarget(defaultCategoryDir) ? defaultCategoryDir : repo.UserRootPath;
        _onImportedCallback = onImportedCallback;
        _targetSpaceId = ResolveTargetSpaceId(doc.Database, candidateIds);
        _songTiStyleId = EnsureSongTiTextStyle(doc.Database);
        _items = DetailClusterEngine.AnalyzeAndCluster(doc.Database, candidateIds, _currentTol, _defaultCategoryDir);

        InitializeUi();
        ReloadCategoryOptions(_defaultCategoryDir);
        RebuildPreviewEntitiesOnCanvas();
        BindGridData(_items.Count > 0 ? _items[0].Index : -1);

        _doc.Database.ObjectModified += OnDatabaseObjectModified;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _doc.Database.ObjectModified -= OnDatabaseObjectModified;
        try
        {
            using (_doc.LockDocument())
            {
                ErasePreviewEntitiesFromCanvas();
            }
        }
        catch
        {
        }
        base.OnFormClosing(e);
    }

    private void InitializeUi()
    {
        Text = "批量拆分入库确认（可在图面拖动青/洋红色范围框夹点后点【重新识别】）";
        Font = new DrawingFont("Microsoft YaHei UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new DrawingSize(980, 560);
        MinimumSize = new DrawingSize(780, 440);
        StartPosition = FormStartPosition.Manual;
        DrawingRectangle workArea = Screen.PrimaryScreen?.WorkingArea ?? new DrawingRectangle(0, 0, 1280, 720);
        Location = new DrawingPoint(
            Math.Max(20, workArea.Right - Width - 30),
            Math.Max(40, (workArea.Height - Height) / 2));
        ShowInTaskbar = false;

        var topPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(10, 9, 10, 6)
        };

        var lblTol = new Label { Text = "聚类间距(mm):", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
        _numTol = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 20000,
            Increment = 100,
            DecimalPlaces = 0,
            Value = (decimal)_currentTol,
            Width = 78,
            Margin = new Padding(0, 2, 8, 0)
        };

        var btnRecluster = new Button
        {
            Text = "重新识别",
            AutoSize = true,
            BackColor = DrawingColor.FromArgb(255, 243, 205),
            FlatStyle = FlatStyle.Flat,
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(0, 1, 14, 0)
        };
        btnRecluster.Click += (_, _) => OnReclusterOrSyncBoxesClicked();

        var lblCat = new Label { Text = "默认分类:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
        _defaultCategoryBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 190,
            Margin = new Padding(0, 2, 6, 0)
        };
        _defaultCategoryBox.SelectedIndexChanged += (_, _) => OnDefaultCategoryChanged();

        var btnNewCat = new Button
        {
            Text = "新建分类...",
            AutoSize = true,
            Margin = new Padding(0, 1, 12, 0)
        };
        btnNewCat.Click += (_, _) => CreateCategoryFromBatch();

        _lblSummary = new Label
        {
            AutoSize = true,
            ForeColor = DrawingColor.DarkBlue,
            Margin = new Padding(0, 6, 0, 0)
        };

        topPanel.Controls.AddRange([lblTol, _numTol, btnRecluster, lblCat, _defaultCategoryBox, btnNewCat, _lblSummary]);

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            BackgroundColor = DrawingColor.White,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2
        };

        var colCheck = new DataGridViewCheckBoxColumn
        {
            Name = "Check",
            HeaderText = "入库",
            FillWeight = 8,
            TrueValue = true,
            FalseValue = false
        };
        var colIdx = new DataGridViewTextBoxColumn { Name = "Idx", HeaderText = "序号", ReadOnly = true, FillWeight = 7 };
        var colName = new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "大样名称（双击编辑）", FillWeight = 32 };
        _categoryColumn = new DataGridViewComboBoxColumn
        {
            Name = "Category",
            HeaderText = "目标分类（可单独修改）",
            FillWeight = 25,
            DisplayMember = "DisplayPath",
            ValueMember = "FullPath",
            FlatStyle = FlatStyle.Flat
        };
        var colSize = new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "图幅尺寸(mm)", ReadOnly = true, FillWeight = 15 };
        var colMode = new DataGridViewTextBoxColumn { Name = "Mode", HeaderText = "识别模式", ReadOnly = true, FillWeight = 13 };

        _grid.Columns.AddRange([colCheck, colIdx, colName, _categoryColumn, colSize, colMode]);
        _grid.DataError += (_, e) => { e.ThrowException = false; };

        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && (e.ColumnIndex == 2 || e.ColumnIndex == 3))
            {
                _grid.BeginEdit(true);
            }
        };

        _grid.CellContentClick += (_, e) =>
        {
            if (_isBinding || e.RowIndex < 0 || e.RowIndex >= _items.Count) return;
            if (e.ColumnIndex == 0)
            {
                if (!_items[e.RowIndex].HasGeometry)
                {
                    _grid.Rows[e.RowIndex].Cells[0].Value = false;
                    _grid.EndEdit();
                    return;
                }

                bool nextState = !_items[e.RowIndex].IsChecked;
                _items[e.RowIndex].IsChecked = nextState;
                _grid.Rows[e.RowIndex].Cells[0].Value = nextState;
                _grid.EndEdit();
                UpdateSummaryText();
            }
        };

        _grid.SelectionChanged += (_, _) =>
        {
            if (_isBinding || _grid.SelectedRows.Count == 0) return;
            int rowIdx = _grid.SelectedRows[0].Index;
            if (rowIdx >= 0 && rowIdx < _items.Count)
            {
                _activeIndex = _items[rowIdx].Index;
                UpdateCanvasBoxHighlight(_activeIndex);
            }
        };

        _grid.CellValueChanged += (_, e) =>
        {
            if (_isBinding || e.RowIndex < 0 || e.RowIndex >= _items.Count) return;
            DetailClusterItem item = _items[e.RowIndex];
            if (e.ColumnIndex == 0)
            {
                item.IsChecked = item.HasGeometry && Convert.ToBoolean(_grid.Rows[e.RowIndex].Cells[0].Value);
                UpdateSummaryText();
            }
            else if (e.ColumnIndex == 2)
            {
                string? raw = _grid.Rows[e.RowIndex].Cells[2].Value?.ToString();
                string cleaned = LibraryPathHelper.SanitizeName(raw);
                if (!string.IsNullOrEmpty(cleaned))
                {
                    item.Name = cleaned;
                    _grid.Rows[e.RowIndex].Cells[2].Value = cleaned;
                }
                else
                {
                    _grid.Rows[e.RowIndex].Cells[2].Value = item.Name;
                }
            }
            else if (e.ColumnIndex == 3)
            {
                string? chosenDir = _grid.Rows[e.RowIndex].Cells[3].Value?.ToString();
                if (!string.IsNullOrWhiteSpace(chosenDir))
                {
                    item.TargetCategoryDir = chosenDir;
                    item.CategoryOverriddenByUser = true;
                }
            }
        };

        var bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(12, 10, 12, 10) };

        var btnSelectAll = new Button { Text = "全选/反选", Location = new DrawingPoint(12, 11), Size = new DrawingSize(92, 34) };
        btnSelectAll.Click += (_, _) =>
        {
            _isBinding = true;
            bool targetState = _items.Any(x => x.HasGeometry && !x.IsChecked);
            for (int i = 0; i < _items.Count; i++)
            {
                bool actualState = _items[i].HasGeometry && targetState;
                _items[i].IsChecked = actualState;
                _grid.Rows[i].Cells[0].Value = actualState;
            }
            _grid.EndEdit();
            _grid.Invalidate();
            _isBinding = false;
            UpdateSummaryText();
        };

        var lblTip = new Label
        {
            Text = "提示：直接点击图面范围框拖动夹点调整范围，调完点【重新识别】；导出格式为 DWG 2018。",
            Location = new DrawingPoint(116, 19),
            AutoSize = true,
            ForeColor = DrawingColor.DimGray
        };

        var btnOk = new Button
        {
            Text = "确认入库",
            Size = new DrawingSize(124, 34),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new DrawingPoint(bottomPanel.Width - 230, 11),
            BackColor = DrawingColor.FromArgb(16, 185, 129),
            ForeColor = DrawingColor.White,
            FlatStyle = FlatStyle.Flat
        };
        btnOk.FlatAppearance.BorderSize = 0;
        btnOk.Click += (_, _) => ExecuteBatchExportAndClose();

        var btnCancel = new Button
        {
            Text = "取消",
            Size = new DrawingSize(86, 34),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new DrawingPoint(bottomPanel.Width - 96, 11)
        };
        btnCancel.Click += (_, _) => Close();

        bottomPanel.Controls.AddRange([btnSelectAll, lblTip, btnOk, btnCancel]);

        Controls.Add(_grid);
        Controls.Add(topPanel);
        Controls.Add(bottomPanel);
    }

    private void ReloadCategoryOptions(string selectDir)
    {
        _isBinding = true;
        try
        {
            _categoryOptions = _repo.GetAllEditableCategoryDirectories(_repo.IsBuiltinMaintenanceMode);
            _defaultCategoryBox.Items.Clear();
            int selIdx = 0;
            for (int i = 0; i < _categoryOptions.Count; i++)
            {
                _defaultCategoryBox.Items.Add(new ComboCategoryWrapper(_categoryOptions[i].DisplayPath, _categoryOptions[i].FullPath));
                if (string.Equals(_categoryOptions[i].FullPath, selectDir, StringComparison.OrdinalIgnoreCase))
                {
                    selIdx = i;
                }
            }
            if (_defaultCategoryBox.Items.Count > 0)
            {
                _defaultCategoryBox.SelectedIndex = selIdx;
            }

            _categoryColumn.DataSource = _categoryOptions.ToList();
        }
        finally
        {
            _isBinding = false;
        }
    }

    private void OnDefaultCategoryChanged()
    {
        if (_isBinding) return;
        if (_defaultCategoryBox.SelectedItem is not ComboCategoryWrapper wrapper) return;

        _defaultCategoryDir = wrapper.FullPath;
        _isBinding = true;
        for (int i = 0; i < _items.Count; i++)
        {
            if (!_items[i].CategoryOverriddenByUser)
            {
                _items[i].TargetCategoryDir = _defaultCategoryDir;
                if (i < _grid.Rows.Count)
                {
                    _grid.Rows[i].Cells[3].Value = _defaultCategoryDir;
                }
            }
        }
        _isBinding = false;
    }

    private void CreateCategoryFromBatch()
    {
        string? name = LibraryPromptDialog.PromptText(this, "新建分类", "请输入新分类名称：", string.Empty);
        if (string.IsNullOrWhiteSpace(name)) return;

        if (!_repo.CreateCategory(_defaultCategoryDir, name, out string createdPath, out string error))
        {
            MessageBox.Show(this, error, "新建分类", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _defaultCategoryDir = createdPath;
        ReloadCategoryOptions(createdPath);
        OnDefaultCategoryChanged();
    }

    private void BindGridData(int activeIndex)
    {
        _isBinding = true;
        _grid.Rows.Clear();

        foreach (DetailClusterItem item in _items)
        {
            string catValue = _categoryOptions.Any(c => string.Equals(c.FullPath, item.TargetCategoryDir, StringComparison.OrdinalIgnoreCase))
                ? item.TargetCategoryDir
                : _repo.UserRootPath;
            int idx = _grid.Rows.Add(
                item.IsChecked,
                item.Index,
                item.Name,
                catValue,
                $"{item.WidthMm:F0} × {item.HeightMm:F0}",
                item.DetectMode);

            if (!item.HasGeometry)
            {
                _grid.Rows[idx].ReadOnly = true;
                _grid.Rows[idx].DefaultCellStyle.ForeColor = DrawingColor.Gray;
            }
        }

        if (activeIndex > 0)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Index == activeIndex)
                {
                    _grid.Rows[i].Selected = true;
                    _activeIndex = activeIndex;
                    break;
                }
            }
        }

        _isBinding = false;
        UpdateSummaryText();
    }

    private void UpdateSummaryText()
    {
        int checkedCount = _items.Count(x => x.HasGeometry && x.IsChecked);
        _lblSummary.Text = $"共识别 {_items.Count} 项，已勾选 {checkedCount} 项";
    }

    private void OnDatabaseObjectModified(object sender, ObjectEventArgs e)
    {
        if (_isInternalUpdating || e.DBObject is null) return;
        DetailClusterItem? item = _items.FirstOrDefault(x => x.BoxEntityId == e.DBObject.ObjectId);
        if (item is null) return;

        if (e.DBObject is Entity boxEnt && DetailClusterEngine.TryGetValidExtents(boxEnt, out Extents3d newBoxExt))
        {
            try
            {
                _isInternalUpdating = true;
                using Transaction tr = _doc.Database.TransactionManager.StartTransaction();
                if (item.LabelEntityId.IsValid && !item.LabelEntityId.IsErased
                    && tr.GetObject(item.LabelEntityId, OpenMode.ForWrite, false, true) is DBText lbl)
                {
                    double boxW = newBoxExt.MaxPoint.X - newBoxExt.MinPoint.X;
                    double boxH = newBoxExt.MaxPoint.Y - newBoxExt.MinPoint.Y;
                    double txtH = LibraryCadBridge.CalculateCenterLabelHeight(boxW, boxH);
                    var centerPt = new Point3d(
                        (newBoxExt.MinPoint.X + newBoxExt.MaxPoint.X) * 0.5,
                        (newBoxExt.MinPoint.Y + newBoxExt.MaxPoint.Y) * 0.5,
                        0);
                    lbl.Height = txtH;
                    lbl.Position = centerPt;
                    lbl.AlignmentPoint = centerPt;
                    lbl.AdjustAlignment(_doc.Database);
                }
                tr.Commit();
            }
            catch
            {
            }
            finally
            {
                _isInternalUpdating = false;
            }
        }
    }

    private void OnReclusterOrSyncBoxesClicked()
    {
        double newTol = (double)_numTol.Value;
        bool tolChanged = Math.Abs(newTol - _lastReclusterTol) > 1e-3;

        using (_doc.LockDocument())
        {
            try { _doc.Editor.SetImpliedSelection(Array.Empty<ObjectId>()); } catch { }

            if (tolChanged)
            {
                _currentTol = newTol;
                _lastReclusterTol = newTol;
                ErasePreviewEntitiesFromCanvas();
                _items = DetailClusterEngine.AnalyzeAndCluster(_doc.Database, _candidateIds, _currentTol, _defaultCategoryDir);
                RebuildPreviewEntitiesOnCanvas();
                BindGridData(_items.Count > 0 ? _items[0].Index : -1);
                _doc.Editor.WriteMessage($"\n[CTLIB] 已按新聚类间距 {_currentTol:F0}mm 重新识别，共 {_items.Count} 项。");
                return;
            }

            HashSet<ObjectId> previewIds = GetAllPreviewEntityIds();
            int adjustedCount = 0;

            using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
            {
                foreach (DetailClusterItem item in _items)
                {
                    if (!item.BoxEntityId.IsValid || item.BoxEntityId.IsErased) continue;
                    if (tr.GetObject(item.BoxEntityId, OpenMode.ForRead) is not Entity boxEnt) continue;
                    if (!DetailClusterEngine.TryGetValidExtents(boxEnt, out Extents3d currentBoxExt)) continue;

                    double pad = DetailClusterEngine.BoxPadding;
                    var innerExt = new Extents3d(
                        new Point3d(currentBoxExt.MinPoint.X + pad, currentBoxExt.MinPoint.Y + pad, 0),
                        new Point3d(currentBoxExt.MaxPoint.X - pad, currentBoxExt.MaxPoint.Y - pad, 0));

                    bool moved = Math.Abs(innerExt.MinPoint.X - item.Bounds.MinPoint.X) > 5.0
                        || Math.Abs(innerExt.MinPoint.Y - item.Bounds.MinPoint.Y) > 5.0
                        || Math.Abs(innerExt.MaxPoint.X - item.Bounds.MaxPoint.X) > 5.0
                        || Math.Abs(innerExt.MaxPoint.Y - item.Bounds.MaxPoint.Y) > 5.0;

                    if (moved)
                    {
                        DetailClusterEngine.RecalculateItemByCustomBox(
                            _doc.Database,
                            _candidateIds,
                            previewIds,
                            item,
                            innerExt,
                            snapBoundsToEntities: false);
                        adjustedCount++;
                    }
                }
                tr.Commit();
            }

            if (adjustedCount > 0)
            {
                RebuildPreviewEntitiesOnCanvas();
                BindGridData(_activeIndex);
                _doc.Editor.WriteMessage($"\n[CTLIB] 已按手动调整后的范围框更新了 {adjustedCount} 项大样。");
            }
        }
    }

    private void ExecuteBatchExportAndClose()
    {
        _grid.EndEdit();
        List<DetailClusterItem> selected = _items.Where(x => x.HasGeometry && x.IsChecked).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "请至少勾选一个有效大样！", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var savedPaths = new List<string>();
        var renamedNotes = new List<string>();
        int failCount = 0;
        string sourceDwg = Path.GetFileName(_doc.Name);

        using (_doc.LockDocument())
        {
            foreach (DetailClusterItem item in selected)
            {
                string targetDir = _repo.IsWritableTarget(item.TargetCategoryDir)
                    ? item.TargetCategoryDir
                    : _repo.UserRootPath;
                Directory.CreateDirectory(targetDir);

                string cleanName = LibraryPathHelper.SanitizeName(item.Name);
                if (string.IsNullOrWhiteSpace(cleanName)) cleanName = $"未命名大样_{item.Index}";
                string expectedPath = Path.Combine(targetDir, $"{cleanName}.dwg");
                string actualPath = LibraryPathHelper.ResolveUniqueDwgPath(targetDir, cleanName);

                if (LibraryCadBridge.ExportToDwg2018(_doc.Database, item.EntityIds.ToArray(), item.BasePointWcs, actualPath, out _))
                {
                    savedPaths.Add(actualPath);
                    if (!string.Equals(expectedPath, actualPath, StringComparison.OrdinalIgnoreCase))
                    {
                        renamedNotes.Add($"{cleanName} → {Path.GetFileNameWithoutExtension(actualPath)}");
                    }

                    string indexRoot = _repo.ResolveRootForPath(actualPath);
                    LibraryIndexStore.Upsert(indexRoot, actualPath, new LibraryItemMetadata
                    {
                        SourceDrawing = sourceDwg,
                        WidthMm = item.WidthMm,
                        HeightMm = item.HeightMm,
                        DetectMode = item.DetectMode,
                        ImportedAtUtc = DateTime.UtcNow
                    });
                }
                else
                {
                    failCount++;
                }
            }
        }

        var summary = new StringBuilder();
        summary.AppendLine($"批量入库完成：成功 {savedPaths.Count} 项（DWG 2018）" + (failCount > 0 ? $"，失败 {failCount} 项" : string.Empty) + "。");
        if (renamedNotes.Count > 0)
        {
            summary.AppendLine();
            summary.AppendLine("以下大样因同名已自动追加序号防覆盖：");
            foreach (string note in renamedNotes.Take(10))
            {
                summary.AppendLine($"• {note}");
            }
            if (renamedNotes.Count > 10)
            {
                summary.AppendLine($"... 等共 {renamedNotes.Count} 项");
            }
        }

        MessageBox.Show(this, summary.ToString(), "批量入库结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
        _onImportedCallback(savedPaths, _defaultCategoryDir);
        Close();
    }

    private void RebuildPreviewEntitiesOnCanvas()
    {
        ErasePreviewEntitiesFromCanvas();
        if (_items.Count == 0) return;

        Database db = _doc.Database;
        _isInternalUpdating = true;
        try
        {
            using Transaction tr = db.TransactionManager.StartTransaction();
            EnsurePreviewLayer(db, tr);
            var space = (BlockTableRecord)tr.GetObject(_targetSpaceId, OpenMode.ForWrite);
            double pad = DetailClusterEngine.BoxPadding;

            foreach (DetailClusterItem item in _items)
            {
                double minX = item.Bounds.MinPoint.X - pad;
                double minY = item.Bounds.MinPoint.Y - pad;
                double maxX = item.Bounds.MaxPoint.X + pad;
                double maxY = item.Bounds.MaxPoint.Y + pad;

                var box = new Polyline(4);
                box.AddVertexAt(0, new Point2d(minX, minY), 0, 0, 0);
                box.AddVertexAt(1, new Point2d(maxX, minY), 0, 0, 0);
                box.AddVertexAt(2, new Point2d(maxX, maxY), 0, 0, 0);
                box.AddVertexAt(3, new Point2d(minX, maxY), 0, 0, 0);
                box.Closed = true;
                box.Layer = DetailClusterEngine.PreviewLayerName;
                box.ColorIndex = item.Index == _activeIndex ? 6 : 4;

                double txtH = LibraryCadBridge.CalculateCenterLabelHeight(maxX - minX, maxY - minY);
                var centerPt = new Point3d((minX + maxX) * 0.5, (minY + maxY) * 0.5, 0);
                var lbl = new DBText
                {
                    Height = txtH,
                    TextString = item.Index.ToString(),
                    ColorIndex = 1,
                    Layer = DetailClusterEngine.PreviewLayerName,
                    HorizontalMode = TextHorizontalMode.TextCenter,
                    VerticalMode = TextVerticalMode.TextVerticalMid,
                    Position = centerPt,
                    AlignmentPoint = centerPt
                };
                if (_songTiStyleId.IsValid)
                {
                    lbl.TextStyleId = _songTiStyleId;
                }

                item.BoxEntityId = space.AppendEntity(box);
                tr.AddNewlyCreatedDBObject(box, true);

                item.LabelEntityId = space.AppendEntity(lbl);
                tr.AddNewlyCreatedDBObject(lbl, true);
            }

            tr.Commit();
            _doc.Editor.UpdateScreen();
        }
        finally
        {
            _isInternalUpdating = false;
        }
    }

    private void UpdateCanvasBoxHighlight(int activeIndex)
    {
        _isInternalUpdating = true;
        try
        {
            using (_doc.LockDocument())
            using (Transaction tr = _doc.Database.TransactionManager.StartTransaction())
            {
                foreach (DetailClusterItem item in _items)
                {
                    if (!item.BoxEntityId.IsValid || item.BoxEntityId.IsErased) continue;
                    if (tr.GetObject(item.BoxEntityId, OpenMode.ForWrite, false) is Entity ent)
                    {
                        ent.ColorIndex = item.Index == activeIndex ? 6 : 4;
                    }
                }
                tr.Commit();
            }
            _doc.Editor.UpdateScreen();
        }
        catch
        {
        }
        finally
        {
            _isInternalUpdating = false;
        }
    }

    private void ErasePreviewEntitiesFromCanvas()
    {
        _isInternalUpdating = true;
        try
        {
            Database db = _doc.Database;
            using Transaction tr = db.TransactionManager.StartTransaction();
            foreach (DetailClusterItem item in _items)
            {
                EraseIfValid(tr, item.BoxEntityId);
                EraseIfValid(tr, item.LabelEntityId);
                item.BoxEntityId = ObjectId.Null;
                item.LabelEntityId = ObjectId.Null;
            }

            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(DetailClusterEngine.PreviewLayerName))
            {
                ObjectId layerId = lt[DetailClusterEngine.PreviewLayerName];
                if (db.Clayer != layerId && tr.GetObject(layerId, OpenMode.ForWrite, false) is LayerTableRecord ltr && !ltr.IsErased)
                {
                    try { ltr.Erase(true); } catch { }
                }
            }
            tr.Commit();
            _doc.Editor.UpdateScreen();
        }
        catch
        {
        }
        finally
        {
            _isInternalUpdating = false;
        }
    }

    private HashSet<ObjectId> GetAllPreviewEntityIds()
    {
        var set = new HashSet<ObjectId>();
        foreach (DetailClusterItem item in _items)
        {
            if (item.BoxEntityId.IsValid) set.Add(item.BoxEntityId);
            if (item.LabelEntityId.IsValid) set.Add(item.LabelEntityId);
        }
        return set;
    }

    private static void EraseIfValid(Transaction tr, ObjectId id)
    {
        if (!id.IsValid || id.IsErased) return;
        if (tr.GetObject(id, OpenMode.ForWrite, false) is DBObject obj && !obj.IsErased)
        {
            obj.Erase(true);
        }
    }

    private static void EnsurePreviewLayer(Database db, Transaction tr)
    {
        var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        if (lt.Has(DetailClusterEngine.PreviewLayerName)) return;

        lt.UpgradeOpen();
        var ltr = new LayerTableRecord
        {
            Name = DetailClusterEngine.PreviewLayerName
        };
        lt.Add(ltr);
        tr.AddNewlyCreatedDBObject(ltr, true);
    }

    private static ObjectId ResolveTargetSpaceId(Database db, ObjectId[] ids)
    {
        if (ids.Length > 0)
        {
            using Transaction tr = db.TransactionManager.StartTransaction();
            foreach (ObjectId id in ids)
            {
                if (id.IsValid && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is Entity ent && ent.BlockId.IsValid)
                {
                    ObjectId ownerSpace = ent.BlockId;
                    tr.Commit();
                    return ownerSpace;
                }
            }
            tr.Commit();
        }

        return SymbolUtilityServices.GetBlockModelSpaceId(db);
    }

    private static ObjectId EnsureSongTiTextStyle(Database db)
    {
        using Transaction tr = db.TransactionManager.StartTransaction();
        var tst = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
        if (tst.Has(PreviewFontStyleName))
        {
            ObjectId existing = tst[PreviewFontStyleName];
            tr.Commit();
            return existing;
        }

        tst.UpgradeOpen();
        using var tstr = new TextStyleTableRecord
        {
            Name = PreviewFontStyleName,
            Font = new Autodesk.AutoCAD.GraphicsInterface.FontDescriptor("宋体", true, false, 0, 0)
        };
        ObjectId newId = tst.Add(tstr);
        tr.AddNewlyCreatedDBObject(tstr, true);
        tr.Commit();
        return newId;
    }

    private sealed record ComboCategoryWrapper(string DisplayPath, string FullPath)
    {
        public override string ToString() => DisplayPath;
    }
}
