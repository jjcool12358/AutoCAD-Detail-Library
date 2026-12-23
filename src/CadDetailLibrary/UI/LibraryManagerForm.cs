using CadDetailLibrary.Compat;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using CadDetailLibrary.Commands;
using CadDetailLibrary.Models;
using CadDetailLibrary.Services;
using DrawingColor = System.Drawing.Color;
using DrawingFont = System.Drawing.Font;
using DrawingPoint = System.Drawing.Point;
using DrawingSize = System.Drawing.Size;

namespace CadDetailLibrary.UI;

internal sealed class LibraryManagerForm : Form
{
    private readonly LibraryRepository _repo;
    private readonly LibrarySettings _settings;
    private readonly string _assemblyLocation = Assembly.GetExecutingAssembly().Location;

    internal LibraryRepository Repository => _repo;

    private readonly TextBox _searchBox = new();
    private readonly Button _captureSingleBtn = new();
    private readonly Button _captureBatchBtn = new();
    private readonly Button _importFilesBtn = new();
    private readonly Button _importFolderBtn = new();
    private readonly Button _importZipBtn = new();
    private readonly Button _exportZipBtn = new();
    private readonly Button _refreshBtn = new();
    private readonly Button _settingsBtn = new();
    private readonly Button _maintenanceBtn = new();

    private readonly Panel _maintenanceBanner = new();
    private readonly Label _maintenanceBannerLabel = new();
    private readonly Button _editVersionBtn = new();
    private readonly Button _lockMaintenanceBtn = new();

    private readonly SplitContainer _outerSplit = new();
    private readonly SplitContainer _innerSplit = new();

    private readonly TreeView _categoryTree = new();
    private readonly ImageList _thumbImages = new();
    private readonly ListView _itemGrid = new();
    private readonly Label _statusLabel = new();

    private readonly PictureBox _previewBox = new();
    private readonly Panel _titleHost = new();
    private readonly Label _itemTitleLabel = new();
    private readonly TextBox _titleEditBox = new();
    private readonly Label _itemMetaLabel = new();
    private readonly Panel _condCard = new();
    private readonly Label _condHintLabel = new();
    private readonly TextBox _conditionsBox = new();
    private readonly Button _saveMetaBtn = new();
    private readonly ComboBox _scaleBox = new();
    private readonly ComboBox _rotationBox = new();
    private readonly CheckBox _insertAsBlockCheck = new();
    private readonly Button _insertBtn = new();
    private readonly ToolTip _toolTip = new();

    private readonly System.Windows.Forms.Timer _thumbTimer = new();
    private List<LibraryItemInfo> _pendingThumbItems = [];
    private int _thumbLoadIndex;
    private int _loadGeneration;

    private LibraryCategoryNode? _selectedCategory;
    private List<LibraryItemInfo> _selectedItems = [];
    private bool _splitInitialized;
    private bool _isEditingTitle;
    private bool _isEditingConditions;
    private string _conditionsBeforeEdit = string.Empty;

    internal LibraryManagerForm(LibraryRepository repo, LibrarySettings settings)
    {
        _repo = repo;
        _settings = settings;

        Text = "设计院通用大样图库管理器 (CTLIB)";
        Font = new DrawingFont("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        KeyPreview = true;
        MinimumSize = new DrawingSize(960, 620);
        Size = new DrawingSize(1160, 730);
        BackColor = DrawingColor.White;

        _thumbImages.ImageSize = new DrawingSize(160, 120);
        _thumbImages.ColorDepth = ColorDepth.Depth32Bit;

        _thumbTimer.Interval = 15;
        _thumbTimer.Tick += OnThumbTimerTick;

        BuildLayout();
        BindEvents();
        LoadSettingsToControls();
        ReloadAllTrees();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_splitInitialized)
        {
            return;
        }

        _splitInitialized = true;
        ApplySafeSplitter(_outerSplit, 180, 540, 235);
        ApplySafeSplitter(_innerSplit, 280, 275, _innerSplit.Width - 295);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _thumbTimer.Stop();
            _thumbTimer.Dispose();
            _toolTip.Dispose();
            _previewBox.Image?.Dispose();
            _thumbImages.Dispose();
        }
        base.Dispose(disposing);
    }

    private static void ApplySafeSplitter(SplitContainer split, int desiredMin1, int desiredMin2, int desiredDistance)
    {
        int available = split.Width - split.SplitterWidth;
        if (available <= 40)
        {
            return;
        }

        int min1 = Math.Min(desiredMin1, Math.Max(25, available / 3));
        int min2 = Math.Min(desiredMin2, Math.Max(25, available - min1 - 20));
        split.Panel1MinSize = 0;
        split.Panel2MinSize = 0;
        split.SplitterDistance = NetCompat.Clamp(desiredDistance, min1, Math.Max(min1, available - min2));
        split.Panel1MinSize = min1;
        split.Panel2MinSize = min2;
    }

    internal void NotifyItemAdded(string savedDwgPath)
    {
        LibraryThumbnailService.InvalidateCache(savedDwgPath);
        ReloadAllTrees(selectDirectory: Path.GetDirectoryName(savedDwgPath), selectFile: savedDwgPath);
    }

    internal void NotifyItemsAdded(IReadOnlyList<string> savedDwgPaths)
    {
        foreach (string path in savedDwgPaths)
        {
            LibraryThumbnailService.InvalidateCache(path);
        }

        string? last = savedDwgPaths.LastOrDefault();
        ReloadAllTrees(
            selectDirectory: string.IsNullOrWhiteSpace(last) ? null : Path.GetDirectoryName(last),
            selectFile: last);
    }

    internal void ReloadFromDisk(string? selectDirectory = null)
    {
        ReloadAllTrees(selectDirectory: selectDirectory ?? _selectedCategory?.FullPath);
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(10, 8, 10, 8)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. 顶部工具栏
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 6)
        };

        _searchBox.Width = 175;
        NetCompat.SetPlaceholder(_searchBox, "搜索大样名称...");
        _searchBox.Margin = new Padding(0, 4, 6, 4);

        _captureSingleBtn.Text = "单件入库";
        _captureSingleBtn.Size = new DrawingSize(82, 28);
        _captureSingleBtn.BackColor = DrawingColor.FromArgb(16, 185, 129);
        _captureSingleBtn.ForeColor = DrawingColor.White;
        _captureSingleBtn.FlatStyle = FlatStyle.Flat;
        _captureSingleBtn.FlatAppearance.BorderSize = 0;

        _captureBatchBtn.Text = "批量拆分入库";
        _captureBatchBtn.Size = new DrawingSize(102, 28);
        _captureBatchBtn.BackColor = DrawingColor.FromArgb(13, 148, 136);
        _captureBatchBtn.ForeColor = DrawingColor.White;
        _captureBatchBtn.FlatStyle = FlatStyle.Flat;
        _captureBatchBtn.FlatAppearance.BorderSize = 0;

        _importFilesBtn.Text = "导入DWG...";
        _importFilesBtn.Size = new DrawingSize(86, 28);

        _importFolderBtn.Text = "导入文件夹...";
        _importFolderBtn.Size = new DrawingSize(96, 28);

        _importZipBtn.Text = "导入图库包...";
        _importZipBtn.Size = new DrawingSize(98, 28);

        _exportZipBtn.Text = "导出我的图库...";
        _exportZipBtn.Size = new DrawingSize(110, 28);
        _toolTip.SetToolTip(_exportZipBtn, "将【我的图库】全部大样、分类与适用条件打包导出为 .zip 分享给同事");

        _refreshBtn.Text = "刷新";
        _refreshBtn.Size = new DrawingSize(56, 28);

        _settingsBtn.Text = "图库路径...";
        _settingsBtn.Size = new DrawingSize(84, 28);

        _maintenanceBtn.Text = "维护模式";
        _maintenanceBtn.Size = new DrawingSize(88, 28);
        _toolTip.SetToolTip(_maintenanceBtn, "输入口令解锁【内置院标库】界面编辑权限 (Ctrl+Shift+M)");

        toolbar.Controls.Add(_searchBox);
        toolbar.Controls.Add(_captureSingleBtn);
        toolbar.Controls.Add(_captureBatchBtn);
        toolbar.Controls.Add(_importFilesBtn);
        toolbar.Controls.Add(_importFolderBtn);
        toolbar.Controls.Add(_importZipBtn);
        toolbar.Controls.Add(_exportZipBtn);
        toolbar.Controls.Add(_refreshBtn);
        toolbar.Controls.Add(_settingsBtn);
        toolbar.Controls.Add(_maintenanceBtn);
        root.Controls.Add(toolbar, 0, 0);

        // 1.5 维护模式醒目横幅（默认隐藏）
        _maintenanceBanner.Dock = DockStyle.Top;
        _maintenanceBanner.Height = 36;
        _maintenanceBanner.BackColor = DrawingColor.FromArgb(255, 247, 237);
        _maintenanceBanner.BorderStyle = BorderStyle.FixedSingle;
        _maintenanceBanner.Padding = new Padding(10, 4, 10, 4);
        _maintenanceBanner.Margin = new Padding(0, 0, 0, 6);
        _maintenanceBanner.Visible = false;

        _maintenanceBannerLabel.Dock = DockStyle.Fill;
        _maintenanceBannerLabel.ForeColor = DrawingColor.FromArgb(194, 65, 12);
        _maintenanceBannerLabel.Font = new DrawingFont("Microsoft YaHei UI", 9f, System.Drawing.FontStyle.Bold);
        _maintenanceBannerLabel.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;

        _lockMaintenanceBtn.Text = "锁定并退出维护";
        _lockMaintenanceBtn.Dock = DockStyle.Right;
        _lockMaintenanceBtn.Width = 114;
        _lockMaintenanceBtn.Margin = new Padding(6, 0, 0, 0);

        _editVersionBtn.Text = "修改院标版本...";
        _editVersionBtn.Dock = DockStyle.Right;
        _editVersionBtn.Width = 114;

        _maintenanceBanner.Controls.Add(_maintenanceBannerLabel);
        _maintenanceBanner.Controls.Add(_editVersionBtn);
        _maintenanceBanner.Controls.Add(_lockMaintenanceBtn);
        root.Controls.Add(_maintenanceBanner, 0, 1);

        // 2. 三栏主区域
        _outerSplit.Dock = DockStyle.Fill;
        _outerSplit.SplitterWidth = 6;

        _innerSplit.Dock = DockStyle.Fill;
        _innerSplit.SplitterWidth = 6;

        BuildCategoryTree();
        BuildItemGrid();
        BuildPreviewPane();

        _outerSplit.Panel2.Controls.Add(_innerSplit);
        root.Controls.Add(_outerSplit, 0, 2);

        // 3. 底部状态栏
        _statusLabel.Dock = DockStyle.Top;
        _statusLabel.Height = 24;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.ForeColor = DrawingColor.FromArgb(71, 85, 105);
        root.Controls.Add(_statusLabel, 0, 3);

        Controls.Add(root);
    }

    private void BuildCategoryTree()
    {
        _categoryTree.Dock = DockStyle.Fill;
        _categoryTree.HideSelection = false;
        _categoryTree.ShowLines = true;
        _categoryTree.ItemHeight = 22;
        _categoryTree.ContextMenuStrip = BuildTreeContextMenu();
        _outerSplit.Panel1.Controls.Add(_categoryTree);
    }

    private void BuildItemGrid()
    {
        _itemGrid.Dock = DockStyle.Fill;
        _itemGrid.View = View.LargeIcon;
        _itemGrid.LargeImageList = _thumbImages;
        _itemGrid.MultiSelect = true;
        _itemGrid.HideSelection = false;
        _itemGrid.BackColor = DrawingColor.FromArgb(248, 250, 252);
        _itemGrid.ContextMenuStrip = BuildItemContextMenu();
        _innerSplit.Panel1.Controls.Add(_itemGrid);
    }

    private void BuildPreviewPane()
    {
        var scrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(8, 0, 4, 0)
        };

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 6
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _previewBox.Dock = DockStyle.Top;
        _previewBox.Height = 160;
        _previewBox.BackColor = DrawingColor.FromArgb(24, 28, 36);
        _previewBox.BorderStyle = BorderStyle.FixedSingle;
        _previewBox.SizeMode = PictureBoxSizeMode.Zoom;
        panel.Controls.Add(_previewBox, 0, 0);

        // 双击可原地改名的图名容器
        _titleHost.Dock = DockStyle.Top;
        _titleHost.Height = 28;
        _titleHost.Margin = new Padding(0, 6, 0, 2);

        _itemTitleLabel.Text = "未选择大样";
        _itemTitleLabel.Font = new DrawingFont("Microsoft YaHei UI", 10f, System.Drawing.FontStyle.Bold);
        _itemTitleLabel.Dock = DockStyle.Fill;
        _itemTitleLabel.AutoEllipsis = true;
        _itemTitleLabel.TextAlign = System.Drawing.ContentAlignment.MiddleLeft;
        _toolTip.SetToolTip(_itemTitleLabel, "双击图名可直接修改（内置库不支持修改）");

        _titleEditBox.Font = new DrawingFont("Microsoft YaHei UI", 9.5f);
        _titleEditBox.Dock = DockStyle.Fill;
        _titleEditBox.Visible = false;

        _titleHost.Controls.Add(_itemTitleLabel);
        _titleHost.Controls.Add(_titleEditBox);
        panel.Controls.Add(_titleHost, 0, 1);

        _itemMetaLabel.Text = "请从左侧或中间选择大样，支持 Ctrl/Shift 多选。";
        _itemMetaLabel.AutoSize = true;
        _itemMetaLabel.MaximumSize = new DrawingSize(260, 0);
        _itemMetaLabel.ForeColor = DrawingColor.FromArgb(100, 116, 139);
        _itemMetaLabel.Margin = new Padding(0, 0, 0, 8);
        panel.Controls.Add(_itemMetaLabel, 0, 2);

        // 醒目突出的「适用条件」卡片（默认只读无保存按钮，双击进入编辑态）
        _condCard.Dock = DockStyle.Top;
        _condCard.Height = 136;
        _condCard.BackColor = DrawingColor.FromArgb(255, 251, 235);
        _condCard.Padding = new Padding(10, 8, 10, 8);
        _condCard.Margin = new Padding(0, 0, 0, 10);
        _condCard.BorderStyle = BorderStyle.FixedSingle;

        var accentBar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 4,
            BackColor = DrawingColor.FromArgb(245, 158, 11)
        };
        var condHeader = new Panel
        {
            Dock = DockStyle.Top,
            Height = 26
        };
        var condTitle = new Label
        {
            Text = "★ 适用条件",
            Font = new DrawingFont("Microsoft YaHei UI", 9.5f, System.Drawing.FontStyle.Bold),
            ForeColor = DrawingColor.FromArgb(180, 83, 9),
            Dock = DockStyle.Left,
            AutoSize = true,
            TextAlign = System.Drawing.ContentAlignment.MiddleLeft
        };
        _condHintLabel.Text = "双击编辑";
        _condHintLabel.Font = new DrawingFont("Microsoft YaHei UI", 8.5f);
        _condHintLabel.ForeColor = DrawingColor.FromArgb(180, 83, 9);
        _condHintLabel.Dock = DockStyle.Right;
        _condHintLabel.AutoSize = true;
        _condHintLabel.TextAlign = System.Drawing.ContentAlignment.MiddleRight;

        _saveMetaBtn.Text = "保存";
        _saveMetaBtn.Dock = DockStyle.Right;
        _saveMetaBtn.Width = 74;
        _saveMetaBtn.BackColor = DrawingColor.FromArgb(245, 158, 11);
        _saveMetaBtn.ForeColor = DrawingColor.White;
        _saveMetaBtn.FlatStyle = FlatStyle.Flat;
        _saveMetaBtn.FlatAppearance.BorderSize = 0;
        _saveMetaBtn.Visible = false;
        condHeader.Controls.Add(condTitle);
        condHeader.Controls.Add(_condHintLabel);
        condHeader.Controls.Add(_saveMetaBtn);

        _conditionsBox.Dock = DockStyle.Fill;
        _conditionsBox.Multiline = true;
        _conditionsBox.ReadOnly = true;
        _conditionsBox.BorderStyle = BorderStyle.None;
        _conditionsBox.ScrollBars = ScrollBars.Vertical;
        _conditionsBox.BackColor = DrawingColor.FromArgb(255, 251, 235);
        NetCompat.SetPlaceholder(_conditionsBox, "双击此处填写该大样的适用部位、规范依据或注意事项...");
        _toolTip.SetToolTip(_conditionsBox, "双击编辑适用条件（内置库只读）");

        _condCard.DoubleClick += (_, _) => BeginConditionsEdit();
        condHeader.DoubleClick += (_, _) => BeginConditionsEdit();
        condTitle.DoubleClick += (_, _) => BeginConditionsEdit();
        _condHintLabel.DoubleClick += (_, _) => BeginConditionsEdit();
        _conditionsBox.DoubleClick += (_, _) => BeginConditionsEdit();
        _conditionsBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && _isEditingConditions)
            {
                e.SuppressKeyPress = true;
                ExitConditionsEdit(restoreValue: true);
            }
        };

        _condCard.Controls.Add(_conditionsBox);
        _condCard.Controls.Add(condHeader);
        _condCard.Controls.Add(accentBar);
        panel.Controls.Add(_condCard, 0, 3);

        var optionsBox = new GroupBox
        {
            Text = "插入设置",
            Dock = DockStyle.Top,
            Height = 122,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 0, 10)
        };

        var lblScale = new Label { Text = "缩放比例：", Location = new DrawingPoint(12, 24), AutoSize = true };
        _scaleBox.Location = new DrawingPoint(88, 20);
        _scaleBox.Width = 150;
        _scaleBox.Items.AddRange(["1", "2", "5", "10", "20", "25", "50", "100", "0.5", "0.2", "0.1"]);

        var lblRot = new Label { Text = "旋转角度：", Location = new DrawingPoint(12, 56), AutoSize = true };
        _rotationBox.Location = new DrawingPoint(88, 52);
        _rotationBox.Width = 150;
        _rotationBox.Items.AddRange(["0", "90", "180", "270"]);

        _insertAsBlockCheck.Text = "以块插入（不勾选则自动炸开）";
        _insertAsBlockCheck.Location = new DrawingPoint(12, 88);
        _insertAsBlockCheck.AutoSize = true;

        optionsBox.Controls.Add(lblScale);
        optionsBox.Controls.Add(_scaleBox);
        optionsBox.Controls.Add(lblRot);
        optionsBox.Controls.Add(_rotationBox);
        optionsBox.Controls.Add(_insertAsBlockCheck);
        panel.Controls.Add(optionsBox, 0, 4);

        _insertBtn.Text = "插入到 CAD";
        _insertBtn.Dock = DockStyle.Top;
        _insertBtn.Height = 38;
        _insertBtn.BackColor = DrawingColor.FromArgb(37, 99, 235);
        _insertBtn.ForeColor = DrawingColor.White;
        _insertBtn.FlatStyle = FlatStyle.Flat;
        _insertBtn.FlatAppearance.BorderSize = 0;
        _insertBtn.Enabled = false;
        _toolTip.SetToolTip(_insertBtn, "也可直接双击缩略图插入到 CAD");
        panel.Controls.Add(_insertBtn, 0, 5);

        scrollHost.Controls.Add(panel);
        _innerSplit.Panel2.Controls.Add(scrollHost);
    }

    private ContextMenuStrip BuildTreeContextMenu()
    {
        var menu = new ContextMenuStrip();
        var newSub = new ToolStripMenuItem("新建子分类...");
        var renameSub = new ToolStripMenuItem("重命名分类...");
        var delSub = new ToolStripMenuItem("删除分类");
        var exportUserZip = new ToolStripMenuItem("导出我的图库 (.zip)...");
        var openDir = new ToolStripMenuItem("在资源管理器中打开");

        newSub.Click += (_, _) => CreateChildCategory();
        renameSub.Click += (_, _) => RenameSelectedCategory();
        delSub.Click += (_, _) => DeleteSelectedCategory();
        exportUserZip.Click += (_, _) => ExportUserLibraryZip();
        openDir.Click += (_, _) => OpenSelectedCategoryFolder();

        menu.Opening += (_, _) =>
        {
            bool canEdit = _selectedCategory is not null && _repo.CanEditRoot(_selectedCategory.RootKind);
            bool isSub = canEdit && _selectedCategory is not null
                && !string.IsNullOrEmpty(_selectedCategory.RelativePath);
            newSub.Enabled = canEdit;
            renameSub.Enabled = isSub;
            delSub.Enabled = isSub;
            exportUserZip.Visible = _selectedCategory?.RootKind == LibraryRootKind.User;
            openDir.Enabled = _selectedCategory is not null && Directory.Exists(_selectedCategory.FullPath);
        };

        menu.Items.AddRange([newSub, renameSub, delSub, exportUserZip, new ToolStripSeparator(), openDir]);
        return menu;
    }

    private ContextMenuStrip BuildItemContextMenu()
    {
        var menu = new ContextMenuStrip();
        var insertExplode = new ToolStripMenuItem("插入到 CAD（独立图元）");
        var insertBlock = new ToolStripMenuItem("插入到 CAD（以块插入）");
        var moveMenu = new ToolStripMenuItem("移动到分类");
        var copyToUser = new ToolStripMenuItem("复制到我的图库");
        var renameItem = new ToolStripMenuItem("重命名...");
        var deleteItem = new ToolStripMenuItem("删除");
        var openFolder = new ToolStripMenuItem("打开所在文件夹");

        insertExplode.Click += (_, _) => TriggerInsert(forceBlock: false);
        insertBlock.Click += (_, _) => TriggerInsert(forceBlock: true);
        renameItem.Click += (_, _) => RenameSelectedItem();
        deleteItem.Click += (_, _) => DeleteSelectedItems();
        openFolder.Click += (_, _) => OpenSelectedItemFolder();

        menu.Opening += (_, _) =>
        {
            int count = _selectedItems.Count;
            bool single = count == 1;
            bool any = count > 0;
            bool allEditable = any && _selectedItems.All(x => _repo.CanEditRoot(x.RootKind));
            bool anyBuiltin = any && _selectedItems.Any(x => x.RootKind == LibraryRootKind.Builtin);

            insertExplode.Enabled = single;
            insertBlock.Enabled = single;
            renameItem.Enabled = single && allEditable;
            deleteItem.Enabled = allEditable;
            deleteItem.Text = count > 1 ? $"批量删除 ({count} 项)" : "删除";
            openFolder.Enabled = single;

            moveMenu.Enabled = allEditable;
            moveMenu.Text = count > 1 ? $"批量移动到分类 ({count} 项)" : "移动到分类";
            moveMenu.DropDownItems.Clear();
            if (allEditable)
            {
                PopulateTargetCategorySubMenu(moveMenu, isCopyMode: false);
            }

            copyToUser.Enabled = anyBuiltin;
            copyToUser.Text = count > 1 ? $"批量复制到我的图库 ({count} 项)" : "复制到我的图库";
            copyToUser.DropDownItems.Clear();
            if (anyBuiltin)
            {
                PopulateTargetCategorySubMenu(copyToUser, isCopyMode: true);
            }
        };

        menu.Items.AddRange([
            insertExplode,
            insertBlock,
            new ToolStripSeparator(),
            moveMenu,
            copyToUser,
            renameItem,
            deleteItem,
            new ToolStripSeparator(),
            openFolder
        ]);
        return menu;
    }

    private void PopulateTargetCategorySubMenu(ToolStripMenuItem parentMenu, bool isCopyMode)
    {
        bool includeBuiltin = !isCopyMode && _repo.IsBuiltinMaintenanceMode;
        List<LibraryCategoryOption> categories = _repo.GetAllEditableCategoryDirectories(includeBuiltin);
        foreach (LibraryCategoryOption cat in categories)
        {
            var subItem = new ToolStripMenuItem(cat.DisplayPath);
            subItem.Click += (_, _) =>
            {
                if (isCopyMode)
                {
                    CopySelectedToUserCategory(cat.FullPath);
                }
                else
                {
                    MoveSelectedToCategory(cat.FullPath);
                }
            };
            parentMenu.DropDownItems.Add(subItem);
        }

        parentMenu.DropDownItems.Add(new ToolStripSeparator());
        var newAndDo = new ToolStripMenuItem(isCopyMode ? "新建分类并复制..." : "新建分类并移动...");
        newAndDo.Click += (_, _) =>
        {
            string? name = LibraryPromptDialog.PromptText(this, "新建分类", "请输入新分类名称：", string.Empty);
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!_repo.CreateCategory(_repo.UserRootPath, name, out string createdPath, out string error))
            {
                MessageBox.Show(this, error, "新建分类", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (isCopyMode)
            {
                CopySelectedToUserCategory(createdPath);
            }
            else
            {
                MoveSelectedToCategory(createdPath);
            }
        };
        parentMenu.DropDownItems.Add(newAndDo);
    }

    private void BindEvents()
    {
        _categoryTree.AfterSelect += (_, e) =>
        {
            if (e.Node?.Tag is LibraryCategoryNode node)
            {
                _selectedCategory = node;
                _settings.LastSelectedCategoryPath = node.FullPath;
                LibrarySettingsStore.Save(_settings, _assemblyLocation);
                RefreshItemsForCurrentCategory();
            }
        };

        _itemGrid.SelectedIndexChanged += (_, _) =>
        {
            CancelInlineTitleEdit();
            _selectedItems = _itemGrid.SelectedItems
                .Cast<ListViewItem>()
                .Select(lvi => lvi.Tag as LibraryItemInfo)
                .Where(info => info is not null)
                .Cast<LibraryItemInfo>()
                .ToList();
            UpdatePreviewPane();
        };

        _itemGrid.DoubleClick += (_, _) =>
        {
            if (_selectedItems.Count == 1)
            {
                TriggerInsert(forceBlock: null);
            }
        };

        _itemGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F2 && _selectedItems.Count == 1)
            {
                e.Handled = true;
                RenameSelectedItem();
            }
        };

        _itemTitleLabel.DoubleClick += (_, _) => BeginInlineTitleEdit();
        _titleEditBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                CommitInlineTitleEdit();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                CancelInlineTitleEdit();
            }
        };
        _titleEditBox.Leave += (_, _) =>
        {
            if (_isEditingTitle)
            {
                CommitInlineTitleEdit();
            }
        };

        _insertBtn.Click += (_, _) => TriggerInsert(forceBlock: null);

        _searchBox.TextChanged += (_, _) => RefreshItemsForCurrentCategory();
        _refreshBtn.Click += (_, _) => ReloadAllTrees(selectDirectory: _selectedCategory?.FullPath);
        _captureSingleBtn.Click += (_, _) => TriggerSingleCapture();
        _captureBatchBtn.Click += (_, _) => TriggerBatchCapture();
        _importFilesBtn.Click += (_, _) => ImportFiles();
        _importFolderBtn.Click += (_, _) => ImportFolder();
        _importZipBtn.Click += (_, _) => ImportLibraryZip();
        _exportZipBtn.Click += (_, _) => ExportUserLibraryZip();
        _settingsBtn.Click += (_, _) => ChangeUserLibraryPath();
        _maintenanceBtn.Click += (_, _) => ToggleMaintenanceMode();
        _editVersionBtn.Click += (_, _) => EditBuiltinVersion();
        _lockMaintenanceBtn.Click += (_, _) => LockMaintenanceMode();
        _saveMetaBtn.Click += (_, _) => SaveCurrentItemMetadata();

        KeyDown += (_, e) =>
        {
            if (e.Control && e.Shift && e.KeyCode == Keys.M)
            {
                e.Handled = true;
                ToggleMaintenanceMode();
            }
        };

        _insertAsBlockCheck.CheckedChanged += (_, _) => SaveInsertSettings();
        _scaleBox.Leave += (_, _) => SaveInsertSettings();
        _rotationBox.Leave += (_, _) => SaveInsertSettings();
        FormClosing += (_, _) =>
        {
            _repo.IsBuiltinMaintenanceMode = false;
            SaveInsertSettings();
        };
    }

    private void BeginInlineTitleEdit()
    {
        if (_selectedItems.Count != 1)
        {
            return;
        }

        LibraryItemInfo item = _selectedItems[0];
        if (!_repo.CanEditRoot(item.RootKind))
        {
            _statusLabel.Text = "内置院标库当前为只读锁定状态，请先解锁维护模式或复制到【我的图库】。";
            return;
        }

        _isEditingTitle = true;
        _titleEditBox.Text = item.Name;
        _itemTitleLabel.Visible = false;
        _titleEditBox.Visible = true;
        _titleEditBox.Focus();
        _titleEditBox.SelectAll();
    }

    private void CancelInlineTitleEdit()
    {
        _isEditingTitle = false;
        _titleEditBox.Visible = false;
        _itemTitleLabel.Visible = true;
    }

    private void CommitInlineTitleEdit()
    {
        if (!_isEditingTitle)
        {
            return;
        }

        string nextName = _titleEditBox.Text.Trim();
        CancelInlineTitleEdit();

        if (_selectedItems.Count != 1 || string.IsNullOrWhiteSpace(nextName))
        {
            return;
        }

        LibraryItemInfo item = _selectedItems[0];
        if (string.Equals(item.Name, nextName, StringComparison.Ordinal))
        {
            return;
        }

        if (!_repo.RenameItem(item.FilePath, nextName, out string newPath, out string error))
        {
            MessageBox.Show(this, error, "修改图名", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        LibraryThumbnailService.InvalidateCache(item.FilePath);
        ReloadAllTrees(selectDirectory: Path.GetDirectoryName(newPath), selectFile: newPath);
    }

    private void LoadSettingsToControls()
    {
        _scaleBox.Text = _settings.DefaultScale.ToString("G", CultureInfo.InvariantCulture);
        _rotationBox.Text = _settings.DefaultRotationDeg.ToString("G", CultureInfo.InvariantCulture);
        _insertAsBlockCheck.Checked = _settings.InsertAsBlock;
    }

    private void SaveInsertSettings()
    {
        if (double.TryParse(_scaleBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale > 0)
        {
            _settings.DefaultScale = scale;
        }

        if (double.TryParse(_rotationBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double rot))
        {
            _settings.DefaultRotationDeg = rot;
        }

        _settings.InsertAsBlock = _insertAsBlockCheck.Checked;
        LibrarySettingsStore.Save(_settings, _assemblyLocation);
    }

    private void ReloadAllTrees(string? selectDirectory = null, string? selectFile = null)
    {
        _categoryTree.BeginUpdate();
        _categoryTree.Nodes.Clear();

        LibraryCategoryNode builtinRoot = _repo.ScanTree(LibraryRootKind.Builtin, _repo.BuiltinRootPath);
        LibraryCategoryNode userRoot = _repo.ScanTree(LibraryRootKind.User, _repo.UserRootPath);

        TreeNode builtinTree = CreateTreeNode(builtinRoot);
        TreeNode userTree = CreateTreeNode(userRoot);
        _categoryTree.Nodes.Add(builtinTree);
        _categoryTree.Nodes.Add(userTree);
        builtinTree.Expand();
        userTree.Expand();
        _categoryTree.EndUpdate();

        string? targetDir = selectDirectory ?? _settings.LastSelectedCategoryPath;
        TreeNode? toSelect = FindNodeByPath(_categoryTree.Nodes, targetDir) ?? userTree;
        _categoryTree.SelectedNode = toSelect;

        if (!string.IsNullOrWhiteSpace(selectFile))
        {
            foreach (ListViewItem lvi in _itemGrid.Items)
            {
                if (lvi.Tag is LibraryItemInfo info
                    && string.Equals(info.FilePath, selectFile, StringComparison.OrdinalIgnoreCase))
                {
                    lvi.Selected = true;
                    lvi.EnsureVisible();
                    break;
                }
            }
        }
    }

    private static TreeNode CreateTreeNode(LibraryCategoryNode category)
    {
        string label = category.DirectItemCount > 0
            ? $"{category.Name} ({category.DirectItemCount})"
            : category.Name;
        var treeNode = new TreeNode(label) { Tag = category };
        foreach (LibraryCategoryNode child in category.Children)
        {
            treeNode.Nodes.Add(CreateTreeNode(child));
        }
        return treeNode;
    }

    private static TreeNode? FindNodeByPath(TreeNodeCollection nodes, string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return null;
        }

        foreach (TreeNode node in nodes)
        {
            if (node.Tag is LibraryCategoryNode cat
                && string.Equals(cat.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }

            TreeNode? childMatch = FindNodeByPath(node.Nodes, fullPath);
            if (childMatch is not null)
            {
                return childMatch;
            }
        }

        return null;
    }

    private void RefreshItemsForCurrentCategory()
    {
        _thumbTimer.Stop();
        _loadGeneration++;
        _selectedItems = [];
        UpdatePreviewPane();

        _itemGrid.BeginUpdate();
        _itemGrid.Items.Clear();
        _thumbImages.Images.Clear();

        if (_selectedCategory is null)
        {
            _itemGrid.EndUpdate();
            _statusLabel.Text = "请选择左侧分类。";
            return;
        }

        string rootPath = _selectedCategory.RootKind == LibraryRootKind.Builtin
            ? _repo.BuiltinRootPath
            : _repo.UserRootPath;
        bool recursive = string.IsNullOrEmpty(_selectedCategory.RelativePath) || !string.IsNullOrWhiteSpace(_searchBox.Text);
        List<LibraryItemInfo> items = _repo.GetItemsInCategory(
            _selectedCategory.FullPath,
            rootPath,
            _selectedCategory.RootKind,
            recursive,
            _searchBox.Text);

        foreach (LibraryItemInfo item in items)
        {
            var lvi = new ListViewItem(item.Name) { Tag = item };
            _itemGrid.Items.Add(lvi);
        }
        _itemGrid.EndUpdate();

        _statusLabel.Text = $"当前分类：{(_selectedCategory.RootKind == LibraryRootKind.Builtin ? "内置院标库" : "我的图库")} / {(string.IsNullOrEmpty(_selectedCategory.RelativePath) ? "全部" : _selectedCategory.RelativePath)}   |   共 {items.Count} 个大样（支持 Ctrl/Shift 多选）";

        if (items.Count == 0)
        {
            return;
        }

        // 先加载已有磁盘缓存，未命中缓存的项交由主线程 Timer 分片生成（遵守 AutoCAD Database 单线程要求）
        _pendingThumbItems = items;
        _thumbLoadIndex = 0;
        _thumbTimer.Start();
    }

    private void OnThumbTimerTick(object? sender, EventArgs e)
    {
        int generation = _loadGeneration;
        int processedInTick = 0;

        while (_thumbLoadIndex < _pendingThumbItems.Count && processedInTick < 2)
        {
            if (generation != _loadGeneration || IsDisposed)
            {
                _thumbTimer.Stop();
                return;
            }

            int idx = _thumbLoadIndex++;
            if (idx >= _itemGrid.Items.Count)
            {
                _thumbTimer.Stop();
                return;
            }

            LibraryItemInfo item = _pendingThumbItems[idx];
            System.Drawing.Bitmap bmp = LibraryThumbnailService.GetOrCreateThumbnailOnUiThread(item.FilePath, item.LastWriteTimeUtc);
            _thumbImages.Images.Add(bmp);
            _itemGrid.Items[idx].ImageIndex = _thumbImages.Images.Count - 1;
            processedInTick++;
        }

        if (_thumbLoadIndex >= _pendingThumbItems.Count)
        {
            _thumbTimer.Stop();
        }
    }

    private void UpdatePreviewPane()
    {
        CancelInlineTitleEdit();
        ExitConditionsEdit(restoreValue: false);

        if (_selectedItems.Count == 0)
        {
            _previewBox.Image?.Dispose();
            _previewBox.Image = null;
            _itemTitleLabel.Text = "未选择大样";
            _itemTitleLabel.Cursor = Cursors.Default;
            _itemMetaLabel.Text = "请从左侧或中间选择大样，支持 Ctrl/Shift 多选。";
            _conditionsBox.Text = string.Empty;
            _condHintLabel.Text = string.Empty;
            _saveMetaBtn.Text = "保存";
            _insertBtn.Enabled = false;
            return;
        }

        if (_selectedItems.Count > 1)
        {
            bool allEditable = _selectedItems.All(x => _repo.CanEditRoot(x.RootKind));
            _previewBox.Image?.Dispose();
            _previewBox.Image = null;
            _itemTitleLabel.Text = $"已选中 {_selectedItems.Count} 个大样";
            _itemTitleLabel.Cursor = Cursors.Default;
            _itemMetaLabel.Text = allEditable
                ? "批量模式：可右键移动到目标分类、批量删除，或在下方双击批量编辑【适用条件】。"
                : "批量模式：包含锁定的内置库大样，可右键复制到【我的图库】。";

            _conditionsBox.Text = string.Empty;
            _condHintLabel.Text = allEditable ? "双击批量编辑" : "内置库只读";
            _saveMetaBtn.Text = $"批量保存 ({_selectedItems.Count})";
            _insertBtn.Enabled = false;
            return;
        }

        LibraryItemInfo item = _selectedItems[0];
        bool isEditable = _repo.CanEditRoot(item.RootKind);

        _itemTitleLabel.Text = item.Name;
        _itemTitleLabel.Cursor = isEditable ? Cursors.IBeam : Cursors.Default;

        string sizeText = item.FileSizeBytes < 1024
            ? $"{item.FileSizeBytes} B"
            : $"{item.FileSizeBytes / 1024.0:F1} KB";
        string sourceText = item.RootKind == LibraryRootKind.User
            ? "我的图库"
            : (_repo.IsBuiltinMaintenanceMode ? "内置院标库（维护中）" : "内置院标库（只读）");
        string catText = string.IsNullOrEmpty(item.CategoryRelativePath) ? "根目录" : item.CategoryRelativePath;

        _itemMetaLabel.Text = $"来源：{sourceText}\n分类：{catText}   |   大小：{sizeText}";

        string metaRoot = _repo.GetRootPath(item.RootKind);
        LibraryItemMetadata? meta = LibraryIndexStore.TryGet(metaRoot, item.FilePath);

        _conditionsBox.Text = meta?.GetEffectiveConditions() ?? string.Empty;
        _condHintLabel.Text = isEditable ? "双击编辑" : "内置库只读";
        _saveMetaBtn.Text = "保存";
        _insertBtn.Enabled = true;

        _previewBox.Image?.Dispose();
        _previewBox.Image = LibraryThumbnailService.GetOrCreateThumbnailOnUiThread(item.FilePath, item.LastWriteTimeUtc);
    }

    private void BeginConditionsEdit()
    {
        if (_isEditingConditions || _selectedItems.Count == 0)
        {
            return;
        }

        bool allEditable = _selectedItems.All(x => _repo.CanEditRoot(x.RootKind));
        if (!allEditable)
        {
            _statusLabel.Text = "内置院标库当前为只读锁定状态，请先解锁维护模式或复制到【我的图库】。";
            return;
        }

        _isEditingConditions = true;
        _conditionsBeforeEdit = _conditionsBox.Text;
        _conditionsBox.ReadOnly = false;
        _conditionsBox.BackColor = DrawingColor.White;
        _conditionsBox.BorderStyle = BorderStyle.FixedSingle;
        _condHintLabel.Visible = false;
        _saveMetaBtn.Visible = true;
        _saveMetaBtn.Enabled = true;
        _conditionsBox.Focus();
        _conditionsBox.SelectionStart = _conditionsBox.TextLength;
    }

    private void ExitConditionsEdit(bool restoreValue)
    {
        if (restoreValue)
        {
            _conditionsBox.Text = _conditionsBeforeEdit;
        }

        _isEditingConditions = false;
        _conditionsBox.ReadOnly = true;
        _conditionsBox.BackColor = DrawingColor.FromArgb(255, 251, 235);
        _conditionsBox.BorderStyle = BorderStyle.None;
        _saveMetaBtn.Visible = false;
        _condHintLabel.Visible = _selectedItems.Count > 0;
    }

    private void SaveCurrentItemMetadata()
    {
        List<LibraryItemInfo> editableItems = _selectedItems.Where(x => _repo.CanEditRoot(x.RootKind)).ToList();
        if (editableItems.Count == 0)
        {
            ExitConditionsEdit(restoreValue: false);
            return;
        }

        string conditions = _conditionsBox.Text.Trim();
        foreach (LibraryItemInfo item in editableItems)
        {
            string metaRoot = _repo.GetRootPath(item.RootKind);
            LibraryItemMetadata existing = LibraryIndexStore.TryGet(metaRoot, item.FilePath)
                ?? new LibraryItemMetadata { ImportedAtUtc = DateTime.UtcNow };
            existing.ApplicableConditions = conditions;
            LibraryIndexStore.Upsert(metaRoot, item.FilePath, existing);
        }

        ExitConditionsEdit(restoreValue: false);
        _statusLabel.Text = editableItems.Count == 1
            ? $"已保存大样“{editableItems[0].Name}”的适用条件。"
            : $"已批量更新 {editableItems.Count} 个大样的适用条件。";
    }

    private void TriggerInsert(bool? forceBlock)
    {
        if (_selectedItems.Count != 1)
        {
            return;
        }

        LibraryItemInfo item = _selectedItems[0];
        SaveInsertSettings();
        bool asBlock = forceBlock ?? _insertAsBlockCheck.Checked;
        var request = new LibraryInsertRequest(
            item.FilePath,
            item.Name,
            _settings.DefaultScale,
            _settings.DefaultRotationDeg,
            asBlock);

        LibraryCommands.TriggerInsertFromUi(request);
    }

    private string ResolveCaptureTargetDir()
    {
        if (_selectedCategory is not null && _repo.CanEditRoot(_selectedCategory.RootKind))
        {
            return _selectedCategory.FullPath;
        }

        return _repo.UserRootPath;
    }

    private void TriggerSingleCapture()
    {
        string targetDir = ResolveCaptureTargetDir();
        _repo.EnsureUserRootExists();
        LibraryCommands.TriggerSingleCaptureFromUi(targetDir);
    }

    private void TriggerBatchCapture()
    {
        string targetDir = ResolveCaptureTargetDir();
        _repo.EnsureUserRootExists();
        LibraryCommands.TriggerBatchCaptureFromUi(targetDir);
    }

    private void ImportFiles()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择要导入的 DWG 大样文件",
            Filter = "AutoCAD 图形 (*.dwg)|*.dwg",
            Multiselect = true
        };
        if (ofd.ShowDialog(this) != DialogResult.OK || ofd.FileNames.Length == 0)
        {
            return;
        }

        string targetDir = ResolveCaptureTargetDir();
        LibraryImportSummary summary = _repo.ImportDwgFiles(ofd.FileNames, targetDir, overwriteExisting: false);
        ReloadAllTrees(selectDirectory: targetDir);
        MessageBox.Show(this, $"导入完成：成功 {summary.ImportedCount} 个，跳过 {summary.SkippedCount} 个。", "导入 DWG");
    }

    private void ImportFolder()
    {
        using var fbd = new FolderBrowserDialog();
        NetCompat.SetFolderDialogTitle(fbd, "选择包含大样 DWG 的文件夹（将保留子目录层级导入到当前可编辑图库）");
        if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            return;
        }

        string targetDir = ResolveCaptureTargetDir();
        LibraryImportSummary summary = _repo.ImportFolder(fbd.SelectedPath, targetDir, overwriteExisting: false);
        ReloadAllTrees(selectDirectory: targetDir);
        MessageBox.Show(this, $"文件夹导入完成：成功 {summary.ImportedCount} 个，跳过 {summary.SkippedCount} 个。", "导入文件夹");
    }

    private void ExportUserLibraryZip()
    {
        using var sfd = new SaveFileDialog
        {
            Title = "导出自定义图库（含分类结构、DWG 与适用条件）",
            Filter = "图库压缩包 (*.zip)|*.zip",
            FileName = $"我的图库_{DateTime.Today:yyyyMMdd}.zip"
        };
        if (sfd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(sfd.FileName))
        {
            return;
        }

        if (!_repo.ExportUserLibraryToZip(sfd.FileName, out int dwgCount, out string error))
        {
            MessageBox.Show(this, $"导出失败：{error}", "导出图库", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        MessageBox.Show(this,
            $"已成功导出 {dwgCount} 个大样到：\n{sfd.FileName}\n\n同事可通过【导入图库包...】一键导入并保留所有分类与适用条件。",
            "导出成功",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ImportLibraryZip()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择同事分享的图库压缩包 (.zip)",
            Filter = "图库压缩包 (*.zip)|*.zip",
            Multiselect = false
        };
        if (ofd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(ofd.FileName))
        {
            return;
        }

        string targetDir = ResolveCaptureTargetDir();
        if (!_repo.ImportLibraryZip(ofd.FileName, targetDir, out int imported, out int skipped, out string error))
        {
            MessageBox.Show(this, $"导入失败：{error}", "导入图库包", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReloadAllTrees(selectDirectory: targetDir);
        MessageBox.Show(this,
            $"图库包导入完成：成功导入 {imported} 个大样" + (skipped > 0 ? $"，跳过 {skipped} 项" : string.Empty) + "（已同步合并分类与适用条件）。",
            "导入图库包",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void ToggleMaintenanceMode()
    {
        if (_repo.IsBuiltinMaintenanceMode)
        {
            LockMaintenanceMode();
            return;
        }

        string? code = LibraryPromptDialog.PromptPasscode(this, "解锁院标库维护模式", "请输入维护口令：");
        if (code is null)
        {
            return;
        }

        if (!LibraryMaintenanceAuth.VerifyPasscode(code))
        {
            MessageBox.Show(this, "口令错误，无法解锁院标库维护模式。", "维护模式", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!LibraryPathHelper.CanUseWritableDirectory(_repo.BuiltinRootPath))
        {
            MessageBox.Show(this,
                $"内置院标库目录当前为只读（无写入权限）：\n{_repo.BuiltinRootPath}",
                "维护模式",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _repo.IsBuiltinMaintenanceMode = true;
        UpdateMaintenanceUi();
        ReloadAllTrees(selectDirectory: _selectedCategory?.FullPath);
    }

    private void LockMaintenanceMode()
    {
        _repo.IsBuiltinMaintenanceMode = false;
        UpdateMaintenanceUi();
        ReloadAllTrees(selectDirectory: _selectedCategory?.FullPath);
    }

    private void UpdateMaintenanceUi()
    {
        bool active = _repo.IsBuiltinMaintenanceMode;
        _maintenanceBanner.Visible = active;
        if (active)
        {
            BuiltinLibraryManifest manifest = BuiltinManifestStore.Load(_repo.BuiltinRootPath);
            _maintenanceBannerLabel.Text = $"当前处于【院标库维护模式】  |  院标版本：{manifest.Version}（{manifest.UpdatedDate}）";
            _maintenanceBtn.Text = "退出维护";
            _maintenanceBtn.BackColor = DrawingColor.FromArgb(245, 158, 11);
            _maintenanceBtn.ForeColor = DrawingColor.White;
            _maintenanceBtn.FlatStyle = FlatStyle.Flat;
        }
        else
        {
            _maintenanceBtn.Text = "维护模式";
            _maintenanceBtn.BackColor = DrawingColor.Transparent;
            _maintenanceBtn.ForeColor = System.Drawing.SystemColors.ControlText;
            _maintenanceBtn.FlatStyle = FlatStyle.Standard;
        }
    }

    private void EditBuiltinVersion()
    {
        BuiltinLibraryManifest current = BuiltinManifestStore.Load(_repo.BuiltinRootPath);
        BuiltinLibraryManifest? updated = LibraryPromptDialog.PromptBuiltinVersion(this, current);
        if (updated is null)
        {
            return;
        }

        if (!BuiltinManifestStore.Save(_repo.BuiltinRootPath, updated, out string error))
        {
            MessageBox.Show(this, $"保存院标版本失败：{error}", "院标版本", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        UpdateMaintenanceUi();
        ReloadAllTrees(selectDirectory: _selectedCategory?.FullPath);
    }

    private void ChangeUserLibraryPath()
    {
        using var fbd = new FolderBrowserDialog();
        NetCompat.SetFolderDialogTitle(fbd, $"选择【我的图库】根目录（当前：{_repo.UserRootPath}）");
#if NET8_0_OR_GREATER
        fbd.InitialDirectory = Directory.Exists(_repo.UserRootPath) ? _repo.UserRootPath : LibraryPathHelper.GetDefaultUserLibraryPath(_assemblyLocation);
#else
        fbd.SelectedPath = Directory.Exists(_repo.UserRootPath) ? _repo.UserRootPath : LibraryPathHelper.GetDefaultUserLibraryPath(_assemblyLocation);
#endif
        if (fbd.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            return;
        }

        _repo.UpdateUserRootPath(fbd.SelectedPath);
        _repo.EnsureUserRootExists();
        _settings.UserLibraryPath = fbd.SelectedPath;
        LibrarySettingsStore.Save(_settings, _assemblyLocation);
        ReloadAllTrees(selectDirectory: fbd.SelectedPath);
    }

    private void CreateChildCategory()
    {
        if (_selectedCategory is null || !_repo.CanEditRoot(_selectedCategory.RootKind))
        {
            return;
        }

        string? name = LibraryPromptDialog.PromptText(this, "新建子分类", "请输入分类名称：", string.Empty);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (!_repo.CreateCategory(_selectedCategory.FullPath, name, out string createdPath, out string error))
        {
            MessageBox.Show(this, error, "新建子分类", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReloadAllTrees(selectDirectory: createdPath);
    }

    private void RenameSelectedCategory()
    {
        if (_selectedCategory is null) return;
        string? name = LibraryPromptDialog.PromptText(this, "重命名分类", "请输入新分类名称：", _selectedCategory.Name);
        if (string.IsNullOrWhiteSpace(name)) return;

        if (!_repo.RenameCategory(_selectedCategory.FullPath, name, out string newPath, out string error))
        {
            MessageBox.Show(this, error, "重命名分类", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReloadAllTrees(selectDirectory: newPath);
    }

    private void DeleteSelectedCategory()
    {
        if (_selectedCategory is null) return;
        if (MessageBox.Show(this, $"确定要删除分类“{_selectedCategory.Name}”及其下全部 DWG 文件吗？",
                "删除分类", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        if (!_repo.DeleteCategory(_selectedCategory.FullPath, out string error))
        {
            MessageBox.Show(this, error, "删除分类", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ReloadAllTrees(selectDirectory: _repo.UserRootPath);
    }

    private void OpenSelectedCategoryFolder()
    {
        if (_selectedCategory is null || !Directory.Exists(_selectedCategory.FullPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_selectedCategory.FullPath}\"") { UseShellExecute = true });
    }

    private void MoveSelectedToCategory(string targetDir)
    {
        List<LibraryItemInfo> targets = _selectedItems.Where(x => _repo.CanEditRoot(x.RootKind)).ToList();
        if (targets.Count == 0) return;

        foreach (LibraryItemInfo item in targets)
        {
            LibraryThumbnailService.InvalidateCache(item.FilePath);
        }

        var (moved, skipped, newPaths) = _repo.MoveItems(targets.Select(x => x.FilePath), targetDir);
        string? selectFile = newPaths.LastOrDefault();
        ReloadAllTrees(selectDirectory: targetDir, selectFile: selectFile);
        _statusLabel.Text = $"已移动 {moved} 项到目标分类" + (skipped > 0 ? $"（跳过 {skipped} 项）" : string.Empty) + "。";
    }

    private void CopySelectedToUserCategory(string targetUserDir)
    {
        List<LibraryItemInfo> sources = _selectedItems.Where(x => x.RootKind == LibraryRootKind.Builtin).ToList();
        if (sources.Count == 0) return;

        int copied = 0;
        string? lastDest = null;
        foreach (LibraryItemInfo src in sources)
        {
            if (_repo.CopyItemToUserLibrary(src.FilePath, targetUserDir, out string destPath, out _))
            {
                copied++;
                lastDest = destPath;
            }
        }

        ReloadAllTrees(selectDirectory: targetUserDir, selectFile: lastDest);
        _statusLabel.Text = $"已复制 {copied} 项到【我的图库】。";
    }

    private void RenameSelectedItem()
    {
        if (_selectedItems.Count != 1) return;
        LibraryItemInfo item = _selectedItems[0];
        if (!_repo.CanEditRoot(item.RootKind))
        {
            _statusLabel.Text = "内置院标库当前为只读锁定状态，请先解锁维护模式或复制到【我的图库】。";
            return;
        }

        string? name = LibraryPromptDialog.PromptText(this, "重命名大样", "请输入新大样名称：", item.Name);
        if (string.IsNullOrWhiteSpace(name)) return;

        if (!_repo.RenameItem(item.FilePath, name, out string newPath, out string error))
        {
            MessageBox.Show(this, error, "重命名大样", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        LibraryThumbnailService.InvalidateCache(item.FilePath);
        ReloadAllTrees(selectDirectory: Path.GetDirectoryName(newPath), selectFile: newPath);
    }

    private void DeleteSelectedItems()
    {
        List<LibraryItemInfo> targets = _selectedItems.Where(x => _repo.CanEditRoot(x.RootKind)).ToList();
        if (targets.Count == 0) return;

        string prompt = targets.Count == 1
            ? $"确定要删除大样“{targets[0].Name}”吗？"
            : $"确定要删除选中的 {targets.Count} 个大样吗？";
        if (MessageBox.Show(this, prompt, "删除大样", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        string? dir = Path.GetDirectoryName(targets[0].FilePath);
        int deleted = 0;
        foreach (LibraryItemInfo item in targets)
        {
            if (_repo.DeleteItem(item.FilePath, out _))
            {
                LibraryThumbnailService.InvalidateCache(item.FilePath);
                deleted++;
            }
        }

        ReloadAllTrees(selectDirectory: dir);
        _statusLabel.Text = $"已删除 {deleted} 个大样。";
    }

    private void OpenSelectedItemFolder()
    {
        if (_selectedItems.Count != 1) return;
        string path = _selectedItems[0].FilePath;
        if (!File.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }
}

internal static class LibraryPromptDialog
{
    internal static string? PromptText(IWin32Window? owner, string title, string prompt, string defaultValue)
    {
        using var form = new Form
        {
            Text = title,
            Font = new DrawingFont("Microsoft YaHei UI", 9f),
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new DrawingSize(360, 126)
        };

        var label = new Label { Text = prompt, Location = new DrawingPoint(14, 14), AutoSize = true };
        var box = new TextBox { Text = defaultValue, Location = new DrawingPoint(14, 40), Width = 330 };
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new DrawingPoint(180, 82), Size = new DrawingSize(76, 28) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new DrawingPoint(268, 82), Size = new DrawingSize(76, 28) };

        form.Controls.AddRange([label, box, ok, cancel]);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        box.SelectAll();

        return form.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
    }

    internal static string? PromptPasscode(IWin32Window? owner, string title, string prompt)
    {
        using var form = new Form
        {
            Text = title,
            Font = new DrawingFont("Microsoft YaHei UI", 9f),
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new DrawingSize(340, 126)
        };

        var label = new Label { Text = prompt, Location = new DrawingPoint(14, 14), AutoSize = true };
        var box = new TextBox { Location = new DrawingPoint(14, 40), Width = 310, UseSystemPasswordChar = true };
        var ok = new Button { Text = "解锁", DialogResult = DialogResult.OK, Location = new DrawingPoint(160, 82), Size = new DrawingSize(76, 28) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new DrawingPoint(248, 82), Size = new DrawingSize(76, 28) };

        form.Controls.AddRange([label, box, ok, cancel]);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }

    internal static BuiltinLibraryManifest? PromptBuiltinVersion(IWin32Window? owner, BuiltinLibraryManifest current)
    {
        using var form = new Form
        {
            Text = "设置院标图库版本",
            Font = new DrawingFont("Microsoft YaHei UI", 9f),
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new DrawingSize(380, 165)
        };

        var lblVer = new Label { Text = "院标版本号：", Location = new DrawingPoint(16, 20), AutoSize = true };
        var verBox = new TextBox { Text = current.Version, Location = new DrawingPoint(108, 16), Width = 250 };

        var lblDate = new Label { Text = "更新日期：", Location = new DrawingPoint(16, 56), AutoSize = true };
        var dateBox = new TextBox { Text = DateTime.Today.ToString("yyyy-MM-dd"), Location = new DrawingPoint(108, 52), Width = 250 };

        var ok = new Button { Text = "保存", DialogResult = DialogResult.OK, Location = new DrawingPoint(194, 110), Size = new DrawingSize(76, 28) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new DrawingPoint(282, 110), Size = new DrawingSize(76, 28) };

        form.Controls.AddRange([lblVer, verBox, lblDate, dateBox, ok, cancel]);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        if (form.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }

        string ver = string.IsNullOrWhiteSpace(verBox.Text) ? current.Version : verBox.Text.Trim();
        string date = string.IsNullOrWhiteSpace(dateBox.Text) ? DateTime.Today.ToString("yyyy-MM-dd") : dateBox.Text.Trim();
        return new BuiltinLibraryManifest
        {
            Version = ver,
            UpdatedDate = date,
            Description = current.Description
        };
    }
}
