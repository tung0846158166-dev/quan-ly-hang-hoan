using System.IO;
using System.Windows;
using QuanLyHangHoan.App.Services;
using QuanLyHangHoan.App.ViewModels;
using QuanLyHangHoan.Data.Sheet;

namespace QuanLyHangHoan.App;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private CloudMode? _cloud;
    private ISingleInstanceGuard? _singleInstanceGuard;
    private System.Threading.Timer? _digestTimer;
    private System.Threading.Timer? _cloudBackupTimer;
    private int _cloudBackupRunning;
    private ITrayService? _trayService;

    /// <summary>Ghi lỗi khởi động/lỗi không bắt được vào thư mục dữ liệu để biết vì sao app không hiện (không có nhật ký thì chỉ thấy "mở lên rồi mất").</summary>

    internal static void LogCrash(string where, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.BaseFolder);
            File.AppendAllText(Path.Combine(AppPaths.BaseFolder, "startup-error.txt"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception) { /* không ghi được thì thôi */ }
    }

    // ---- Tự cập nhật (29/11/2026): 2 phút sau khi mở rồi 6 tiếng/lần hỏi GitHub; mỗi bản mới chỉ hỏi một lần mỗi lần mở app ----
    private System.Threading.Timer? _updateTimer;
    private Version? _askedUpdate;
    private void StartUpdateChecks(MainWindow window)
    {
        if (Services.UpdateService.CurrentVersion() is null) return;   // bản chạy thử từ mã nguồn
        _updateTimer = new System.Threading.Timer(async _ =>
        {
            try
            {
                var u = await Services.UpdateService.CheckAsync();
                if (u is null || u.Version == _askedUpdate) return;
                _askedUpdate = u.Version;
                await Dispatcher.InvokeAsync(async () =>
                {
                    var msg = $"Có bản cập nhật mới {u.Version} (đang dùng {Services.UpdateService.CurrentVersion()}).\n\n" +
                              (u.Notes.Length > 0 ? u.Notes + "\n\n" : "") +
                              "Cập nhật ngay? Phần mềm sẽ tự đóng, cài bản mới rồi tự mở lại (khoảng 1 phút). Dữ liệu giữ nguyên.";
                    if (MessageBox.Show(window, msg, "Cập nhật Quản Lý Hàng Hoàn", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
                    try { _mainViewModel?.ShowToast("Đang tải bản cập nhật...", false); } catch { }
                    if (await Services.UpdateService.DownloadAndRunAsync(u)) window.RequestExplicitExit();
                    else MessageBox.Show(window, "Tải bản cập nhật không thành công. Phần mềm sẽ thử lại sau.", "Cập nhật", MessageBoxButton.OK, MessageBoxImage.Warning);
                }).Task.Unwrap();
            }
            catch (Exception) { /* mất mạng / GitHub giới hạn: lần sau thử lại, không làm phiền */ }
        }, null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(6));
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("Lỗi không bắt được (giao diện)", args.Exception);
            // 28/11/2026: lỗi giao diện lặt vặt (vd nhấp đúp trúng chữ) KHÔNG được làm tắt cả phần mềm: ghi lại, báo nhỏ, chạy tiếp
            if (_mainViewModel is { } vm)
            {
                args.Handled = true;
                try { vm.ShowToast("Có lỗi nhỏ ở thao tác vừa rồi, phần mềm vẫn chạy bình thường (đã ghi lại để sửa).", true); } catch { }
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception ex) LogCrash("Lỗi không bắt được (nền)", ex); };
        ApplyAppIconToAllWindows();
        try
        {
            StartCore(e);
        }
        catch (Exception ex)
        {
            LogCrash("Lỗi khi khởi động", ex);
            MessageBox.Show("App không khởi động được:\n" + ex.Message + "\n\nChi tiết đã ghi vào: " + Path.Combine(AppPaths.BaseFolder, "startup-error.txt"),
                "Quản lý hàng hoàn", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// Biểu tượng "HOÀN HÀNG" cho MỌI cửa sổ (thanh taskbar, Alt+Tab, góc tiêu đề) thay biểu tượng mặc định của Windows (27/11/2026).
    /// </summary>
    private static void ApplyAppIconToAllWindows()
    {
        try
        {
            var icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/QuanLyHangHoan.App;component/app.ico", UriKind.Absolute));
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is Window w && w.Icon is null) w.Icon = icon;
            }));
        }
        catch (Exception) { /* thiếu biểu tượng: dùng biểu tượng mặc định, không làm hỏng khởi động */ }
    }

    private void StartCore(StartupEventArgs e)
    {
        base.OnStartup(e);

        var isDemoMode = e.Args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
        var startInTray = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        _singleInstanceGuard = isDemoMode
            ? new FakeSingleInstanceGuard()
            : new WindowsSingleInstanceGuard();
        if (!_singleInstanceGuard.TryAcquire(() => Dispatcher.BeginInvoke(() =>
        {
            if (MainWindow is MainWindow mw)
            {
                mw.RestoreFromTray();
            }
        })))
        {
            Shutdown(0);
            return;
        }

        IFolderPickerService folderPicker = new WindowsFolderPickerService();
        IFileSaveService fileSaveService = new WindowsFileSaveService();
        IScanSoundPlayer soundPlayer = isDemoMode ? new NoOpScanSoundPlayer() : new SystemScanSoundPlayer();
        IImageFilePickerService imagePicker = new WindowsImageFilePickerService();
        IImportFilePickerService importFilePicker = new WindowsImportFilePickerService();

        IAutoStartService autoStartService = isDemoMode
            ? new FakeAutoStartService()
            : new WindowsAutoStartService();
        ITrayService trayService = isDemoMode
            ? new FakeTrayService()
            : new WindowsTrayService();
        INotificationService notificationService = isDemoMode
            ? new FakeNotificationService()
            : new WindowsTrayNotificationService(trayService);
        IAlertNotifyStateStore alertStateStore = isDemoMode
            ? new InMemoryAlertNotifyStateStore()
            : new FileAlertNotifyStateStore(AppPaths.AlertNotifyStatePath);
        _trayService = trayService;

        MainViewModel mainViewModel;
        ISyncController? realSyncController = null;
        IFolderWatchController? realFolderWatchController = null;
        ISheetSyncController? realSheetSyncController = null;
        ISaleworkController? realSaleworkController = null;
        if (isDemoMode)
        {
            var fakeData = new FakeDataService(enableMutableDemoStore: true);
            ILegacyImporter fakeImporter = new FakeLegacyImporter(fakeData.GetCurrentTime);
            IPhotoProvider noOpPhotos = new NoOpPhotoProvider();
            IScanService fakeScan = new FakeScanService(fakeData.GetReturnOrders(40), fakeData.GetCurrentTime);
            ISyncController fakeSync = new FakeSyncController();
            IOrderEditService fakeEdit = new FakeOrderEditService(fakeData);
            IFolderWatchController fakeFolderWatch = new FakeFolderWatchController();
            ISheetSyncController fakeSheetSync = new FakeSheetSyncController();
            ISaleworkController fakeSalework = new FakeSaleworkController();
            IFileImportController fakeFileImport = new FakeFileImportController();
            IReturnWatchService fakeReturnWatch = new FakeReturnWatchService();
            var demoNow = fakeData.GetCurrentTime();
            var fakeCloud = new FakeCloudLink();
            fakeCloud.Set(
                CloudState.Connected,
                error: null,
                quota: new CloudQuota(demoNow.ToString("yyyy-MM-dd"), 8200, 100000, 5100, 100000, 90000, 5000000, "ok"),
                lastSync: demoNow,
                role: "owner",
                deviceName: "Máy tính kho (Demo)",
                baseUrl: "https://qlhh-demo.workers.dev");
            mainViewModel = new MainViewModel(
                fakeData,
                fakeData,
                fakeData,
                fakeData,
                fakeImporter,
                folderPicker,
                fileSaveService,
                isDemoMode: true,
                archiveSweeper: new NoOpArchiveSweeper(),
                photoProvider: noOpPhotos,
                photoViewerService: new WindowsPhotoViewerService(noOpPhotos),
                scanService: fakeScan,
                soundPlayer: soundPlayer,
                imagePicker: imagePicker,
                syncController: fakeSync,
                uiSettingsStore: new UiSettingsStore(null, isDemoMode: true),
                orderEditService: fakeEdit,
                orderActionDialogService: new WpfOrderActionDialogService(),
                folderWatchController: fakeFolderWatch,
                sheetSyncController: fakeSheetSync,
                saleworkController: fakeSalework,
                fileImportController: fakeFileImport,
                importFilePickerService: importFilePicker,
                returnWatchService: fakeReturnWatch,
                autoStartService: autoStartService,
                trayService: trayService,
                notificationService: notificationService,
                alertNotifyStateStore: alertStateStore,
                cloudLink: fakeCloud,
                stockStore: DemoStock.Create(demoNow));
            mainViewModel.WarehouseVm?.Attach(complain: (_, _) => Task.FromResult<string?>(null), extraOrders: DemoStock.Returns(demoNow));
        }
        else
        {
            var initialized = AppStartupInitializer.TryInitializeDatabase(
                AppPaths.DatabasePath,
                (title, message) => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error));
            if (!initialized)
            {
                Shutdown(1);
                return;
            }

            var sqliteProvider = new SqliteOrderProvider(AppPaths.DatabasePath);
            ILegacyImporter sqliteImporter = new SqliteLegacyImporter(AppPaths.LegacyCopiesFolder, AppPaths.DatabasePath);
            // Công tắc cloud: --cloud hoặc đã ghép thiết bị. Tắt thì mọi thứ như cũ (SQLite cục bộ + MQTT).
            _cloud = CloudMode.IsEnabled(e.Args) ? new CloudMode(AppPaths.DatabasePath, new DpapiProtector()) : null;
            // chế độ cloud: tự lưu trữ và tạo đơn mới đều đi qua cloud (không ghi riêng vào máy).
            // PHẢI tạo SAU khi có _cloud (30/11/2026: trước đây tạo trước nên luôn chỉ dời trong máy, cloud ghi đè lại -> không đơn nào vào lưu trữ từ 26/11)
            IArchiveSweeper archiveSweeper = _cloud is { } cs
                ? new CloudArchiveSweeper(AppPaths.DatabasePath, () => cs.Link.CanWrite,
                    (ops, ct) => cs.Link.Api is { } a ? a.OpsAsync(ops, ct) : throw new QuanLyHangHoan.Data.Cloud.CloudApiException("unavailable", "Chưa kết nối cloud.", 0))
                : new SqliteArchiveSweeper(AppPaths.DatabasePath);
            var cloudForPhotos = _cloud;
            // Cloud: ảnh trong máy trước, không có thì tải từ cloud (ảnh điện thoại chụp, ảnh đã chuyển lên) và lưu đệm
            IPhotoProvider photoProvider = cloudForPhotos is not null
                ? new CloudPhotoProvider(AppPaths.DatabasePath, () => cloudForPhotos.Link.Api)
                : new SqlitePhotoProvider(AppPaths.DatabasePath);
            if (cloudForPhotos is not null)
                _ = Task.Run(() => { try { QuanLyHangHoan.Data.Cloud.CloudPhotoCache.Prune(AppPaths.DatabasePath, TimeSpan.FromDays(90)); } catch (Exception) { } });
            IPhotoViewerService photoViewerService = new WindowsPhotoViewerService(photoProvider);
            IScanService sqliteScan = _cloud?.Scan ?? new SqliteScanService(AppPaths.DatabasePath);
            realSyncController = new RealSyncController(AppPaths.DatabasePath, AppPaths.SettingsPath);
            IOrderEditService sqliteEdit = _cloud?.Edit ?? new SqliteOrderEditService(AppPaths.DatabasePath);
            // Cloud (26/11/2026): nạp file / thư mục / Salework gửi lên cloud gộp, cùng đường với điện thoại (không gộp vào máy -> không trùng khi 2 máy nạp cùng lúc)
            var cloudForImport = _cloud;
            QuanLyHangHoan.Data.Cloud.CloudImportSink? importSink = cloudForImport is null ? null
                : new QuanLyHangHoan.Data.Cloud.CloudImportSink(() => cloudForImport.Link.Api, () => cloudForImport.Link.CanWrite);
            realFolderWatchController = new RealFolderWatchController(
                AppPaths.DatabasePath,
                AppPaths.FolderWatchStatePath,
                () => DateTime.Now,
                cloud: importSink);
            // Sổ kho: chỉ ĐỌC hai tab của Sheet, không đụng dữ liệu hàng hoàn
            var stockSheet = new SheetSyncService(AppPaths.DatabasePath, AppPaths.SheetSyncStatePath, new DpapiProtector(), () => DateTime.Now);
            realSheetSyncController = new RealSheetSyncController(
                AppPaths.DatabasePath,
                AppPaths.SheetSyncStatePath,
                new DpapiProtector(),
                () => DateTime.Now);
            // Cloud: Sheet do Apps Script gửi thẳng lên cloud, máy tính không nạp Sheet (tránh hai nơi cùng ghi).
            if (_cloud is not null) realSheetSyncController = new CloudSheetSyncController(realSheetSyncController);
            realSaleworkController = new RealSaleworkController(
                AppPaths.DatabasePath,
                AppPaths.SaleworkAutoStatePath,
                AppPaths.SaleworkWebViewFolder,
                () => DateTime.Now,
                importSink);
            IFileImportController realFileImport = new RealFileImportController(AppPaths.DatabasePath, () => DateTime.Now, importSink);
            IReturnWatchService sqliteReturnWatch = _cloud?.ReturnWatch ?? new SqliteReturnWatchService(AppPaths.DatabasePath);
            var aiStore = new QuanLyHangHoan.Data.Ai.AiSettingsStore(AppPaths.BaseFolder);
            var notifCenter = isDemoMode ? null : new NotificationCenter(new FileNotificationStore(AppPaths.NotificationsPath));
            var stockStore = new QuanLyHangHoan.Data.StockStore(AppPaths.StockPath);
            mainViewModel = new MainViewModel(
                sqliteProvider,
                sqliteProvider,
                sqliteProvider,
                sqliteProvider,
                sqliteImporter,
                folderPicker,
                fileSaveService,
                isDemoMode: false,
                archiveSweeper: archiveSweeper,
                photoProvider: photoProvider,
                photoViewerService: photoViewerService,
                deferInitialLoad: true,
                scanService: sqliteScan,
                soundPlayer: soundPlayer,
                imagePicker: imagePicker,
                syncController: realSyncController,
                uiSettingsStore: new UiSettingsStore(AppPaths.SettingsPath, isDemoMode: false),
                orderEditService: sqliteEdit,
                orderActionDialogService: new WpfOrderActionDialogService(),
                folderWatchController: realFolderWatchController,
                sheetSyncController: realSheetSyncController,
                saleworkController: realSaleworkController,
                fileImportController: realFileImport,
                importFilePickerService: importFilePicker,
                returnWatchService: sqliteReturnWatch,
                autoStartService: autoStartService,
                trayService: trayService,
                notificationService: notificationService,
                alertNotifyStateStore: alertStateStore,
                backupController: new SqliteBackupController(AppPaths.DatabasePath),
                aiSettingsStore: aiStore,
                aiOrderLoader: () => QuanLyHangHoan.Data.OrderRepository.LoadShared(AppPaths.DatabasePath),
                aiActivityLoader: (limit, type, text) => QuanLyHangHoan.Data.AuditLogReader.Read(AppPaths.DatabasePath, limit, 0, type, text),
                aiReturnWatch: all => QuanLyHangHoan.Data.ReturnWatchService.ActiveMarks(AppPaths.DatabasePath, all),
                activityLogProvider: new SqliteActivityLogProvider(AppPaths.DatabasePath),
                orderExportService: new OrderExportService(fileSaveService),
                notificationCenter: notifCenter,
                newOrderCreator: isDemoMode ? null : _cloud is { } cn
                    ? new CloudNewOrderCreator(() => cn.Link.CanWrite,
                        (op, ct) => cn.Link.Api is { } a ? a.OpAsync(op, ct) : throw new QuanLyHangHoan.Data.Cloud.CloudApiException("unavailable", "Chưa kết nối cloud.", 0))
                    : new SqliteNewOrderCreator(AppPaths.DatabasePath),
                newOrderDialogService: new WindowsNewOrderDialogService(),
                diagnosticsProvider: new SqliteDiagnosticsProvider(AppPaths.DatabasePath, new UiSettingsStore(AppPaths.SettingsPath, isDemoMode: false)),
                // Chưa bật cloud: null giữ nguyên giao diện/hành vi cũ.
                cloudLink: _cloud?.Link,
                cloudImportLog: _cloud is { } cl
                    ? ct => cl.Link.Api is { } api ? api.ImportLogAsync(ct)
                        : throw new QuanLyHangHoan.Data.Cloud.CloudApiException("unavailable", "Chưa kết nối cloud.", 0)
                    : null,
                stockStore: stockStore,
                stockTabFetcher: stockSheet.HasUrl ? tab => stockSheet.FetchTabAsync(tab) : null);
            if (_cloud is { } cloud)
            {
                var vmForCloud = mainViewModel;
                // ghi nhận lúc người dùng thao tác (nạp lại từ cloud hoãn tới lúc dừng tay)
                System.Windows.Input.InputManager.Current.PreProcessInput += (_, ev) =>
                {
                    if (ev.StagingItem.Input is System.Windows.Input.MouseButtonEventArgs or System.Windows.Input.KeyEventArgs or System.Windows.Input.MouseWheelEventArgs)
                        Services.UserActivity.Touch();
                };
                // sổ kho dùng chung: điện thoại cho hàng hoàn vào kệ được cả khi máy này tắt
                if (vmForCloud.WarehouseVm is { } warehouse)
                {
                    warehouse.UseCloud(orders => cloud.Link.Api is { } api
                        ? QuanLyHangHoan.Data.Cloud.StockCloudSync.RunAsync(stockStore, api, cloud.Link.Role == "owner", orders, DateTime.Now)
                        : System.Threading.Tasks.Task.FromResult(0));
                    var stockTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
                    stockTimer.Tick += (_, _) => _ = warehouse.SyncCloudAsync();
                    stockTimer.Start();
                }
                cloud.Start(() => vmForCloud.ReloadAllDataAsync(), a => Dispatcher.BeginInvoke(a));
                // nạp xong ở máy này thì đẩy các đơn đã đổi lên cloud cho mọi máy
                realFolderWatchController.Completed += r => { _ = cloud.PublishAsync("folder"); };
                realSaleworkController.Completed += r => { _ = cloud.PublishAsync("salework"); };
                realFileImport.Completed += r => { _ = cloud.PublishAsync("file"); };
                cloud.Published += (note, isError) => Dispatcher.BeginInvoke(() => vmForCloud.ShowToast(note, isError));
                // AI dùng khóa trên cloud (token thiết bị); khóa trên máy không dùng nữa
                aiStore.UseCloud(() => cloud.AiAccess);
                cloud.AiAccessChanged += () => Dispatcher.BeginInvoke(() => vmForCloud.AiChatVm.RefreshKeyState());
                // SAO LƯU TOÀN BỘ CLOUD VỀ MÁY mỗi ngày một lần (chủ dự án 28/11/2026): mọi bảng + nhật ký + ảnh, đúng định dạng
                // cloud-transfer.mjs (khôi phục bằng "restore --dir"). Chỉ máy chủ shop làm được (máy khác bị từ chối thì thôi).
                var backupRoot = System.IO.Path.Combine(AppPaths.BaseFolder, "backups", "cloud");
                _cloudBackupTimer = new System.Threading.Timer(async _ =>
                {
                    if (System.Threading.Interlocked.Exchange(ref _cloudBackupRunning, 1) == 1) return;
                    try
                    {
                        var now = DateTime.Now;
                        if (QuanLyHangHoan.Data.Cloud.CloudFullBackup.DoneFor(backupRoot, now) || cloud.Link.Api is not { } api) return;
                        if (cloud.Link.Quota is { RowsReadPercent: >= 50 }) return;   // để dành lượt đọc cho việc quét; sau 07:00 có hạn mức mới thì sao lưu
                        var r = await QuanLyHangHoan.Data.Cloud.CloudFullBackup.RunAsync(backupRoot, now,
                            (t, off, after, ct) => api.TransferExportAsync(t, off, after, ct), (k, ct) => api.TransferBlobAsync(k, ct), ct => api.TransferCountsAsync(ct));
                        _ = Dispatcher.BeginInvoke(() => notifCenter?.Add(NotificationLevel.Info, "backup", "💾 Đã sao lưu cloud về máy",
                            $"{r.Rows:N0} dòng dữ liệu, {r.Photos:N0} tệp ảnh ({r.NewPhotos:N0} ảnh mới) -> {r.Folder}"));
                    }
                    catch (QuanLyHangHoan.Data.Cloud.CloudApiException e) when (e.Status == 403) { _cloudBackupTimer?.Dispose(); }   // không phải máy chủ shop
                    catch (Exception) { /* mất mạng / lỗi ghi: lần sau (30 phút) thử lại */ }
                    finally { System.Threading.Interlocked.Exchange(ref _cloudBackupRunning, 0); }
                }, null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(30));

                // gợi ý AI theo khung giờ (cloud viết lúc 8:00, 10:30, 13:30, 16:30, 19:00, 21:00): hỏi mỗi 10 phút, đưa vào chuông thông báo
                if (notifCenter is not null)
                {
                    var poller = new CloudDigestPoller(
                        ct => cloud.Link.Api is { } a ? a.AiDigestsAsync(12, ct) : throw new QuanLyHangHoan.Data.Cloud.CloudApiException("unavailable", "Chưa kết nối cloud.", 0),
                        System.IO.Path.Combine(AppPaths.BaseFolder, "ai_digest_seen.txt"));
                    _digestTimer = new System.Threading.Timer(async _ =>
                    {
                        try
                        {
                            foreach (var d in await poller.PollAsync())
                                _ = Dispatcher.BeginInvoke(() => notifCenter.Add(NotificationLevel.Info, "ai", $"✨ AI gợi ý lúc {d.Slot}", d.Text));
                        }
                        catch (Exception) { /* lỗi bất ngờ (ghi tệp, mạng...): bỏ qua lượt này, 10 phút sau hỏi lại; không để tắt phần mềm */ }
                    }, null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(10));
                }
            }
        }

        _mainViewModel = mainViewModel;
        Views.PageHost.PrewarmEnabled = true;   // dựng sẵn ngầm các bảng chính lúc rảnh tay (27/11/2026: đỡ lag lần đầu mở tab)
        var mainWindow = new MainWindow
        {
            DataContext = mainViewModel
        };
        MainWindow = mainWindow;
        StartUpdateChecks(mainWindow);

        trayService.OpenRequested += () => Dispatcher.BeginInvoke(() => mainWindow.RestoreFromTray());
        trayService.ExitRequested += () => Dispatcher.BeginInvoke(() => mainWindow.RequestExplicitExit());
        notificationService.NotificationClicked += () => Dispatcher.BeginInvoke(() =>
        {
            mainWindow.RestoreFromTray();
            mainViewModel.NavigateByKey("home");
        });
        trayService.Initialize();

        if (!startInTray)
        {
            mainWindow.Show();
            // chụp ảnh xem thử giao diện (chỉ dữ liệu mẫu): mở sẵn thanh menu
            if (isDemoMode && e.Args.FirstOrDefault(x => x.StartsWith("--search=", StringComparison.OrdinalIgnoreCase)) is { } searchArg)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => mainViewModel.GlobalSearchText = searchArg[9..].Replace("_", " "));
            if (isDemoMode && e.Args.Contains("--dark")) ThemeService.ApplyTheme(ThemeService.DarkTheme);
            if (isDemoMode && e.Args.Contains("--open-ai"))
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => mainViewModel.AiChatVm.IsPanelOpen = true);
            if (isDemoMode && e.Args.Contains("--stats-main"))
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => mainViewModel.StatisticsVm.ScopeFilter = "main_only");
            // chụp ảnh xem thử (chỉ dữ liệu mẫu): mở chi tiết đơn đầu tiên của bảng Shopee
            if (isDemoMode && e.Args.Any(x => x.Equals("--open-detail", StringComparison.OrdinalIgnoreCase)))
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => { if (mainViewModel.ReturnsVm.VisibleOrders.FirstOrDefault() is { } row) mainViewModel.ReturnsVm.OpenDetailCommand.Execute(row); });
            // chụp ảnh xem thử (chỉ dữ liệu mẫu): mở thẳng một trang, vd --page=shopee_return
            if (isDemoMode && e.Args.FirstOrDefault(x => x.StartsWith("--page=", StringComparison.OrdinalIgnoreCase)) is { } pageArg)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => mainViewModel.NavigateByKey(pageArg[7..]));
            if (isDemoMode && e.Args.Contains("--select-first"))
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => mainViewModel.ReturnsVm.SelectedRow = mainViewModel.ReturnsVm.VisibleOrders.FirstOrDefault());
            if (isDemoMode && e.Args.Any(x => x.Equals("--toggle-demo", StringComparison.OrdinalIgnoreCase)))
            {
                QuanLyHangHoan.App.MainWindow.PinSidebarForPreview = true;
                var tg = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                tg.Tick += (_, _) => mainViewModel.IsSidebarExpanded = !mainViewModel.IsSidebarExpanded;
                tg.Start();
            }
            // tự kiểm tra chuyển động (chỉ dữ liệu mẫu): mở thanh menu rồi tự đổi mục mỗi 1,6 s để chụp khung hình từ bên ngoài
            if (isDemoMode && e.Args.Any(x => x.Equals("--nav-demo", StringComparison.OrdinalIgnoreCase)))
            {
                QuanLyHangHoan.App.MainWindow.PinSidebarForPreview = true; mainViewModel.IsSidebarExpanded = true;
                var keys = new[] { "returns", "stats", "home" };
                var step = 0;
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
                t.Tick += (_, _) => mainViewModel.NavigateByKey(keys[step++ % keys.Length]);
                t.Start();
            }
            if (isDemoMode && e.Args.Any(x => x.Equals("--sidebar-open", StringComparison.OrdinalIgnoreCase))) { QuanLyHangHoan.App.MainWindow.PinSidebarForPreview = true; mainViewModel.IsSidebarExpanded = true; }
        }

        if (!isDemoMode)
        {
            // chế độ cloud: không chạy MQTT/ntfy (điện thoại đồng bộ qua cloud)
            if (_cloud is null) realSyncController?.Start();
            // máy phụ không nạp đơn (thư mục / Google Sheet): chỉ máy chính nạp, tránh hai máy cùng nạp
            if (realFolderWatchController?.Enabled == true && !AppEdition.IsSecondary)
            {
                realFolderWatchController.Start();
            }
            if (realSheetSyncController?.Enabled == true && realSheetSyncController.HasUrl && !AppEdition.IsSecondary)
            {
                realSheetSyncController.Start();
            }
            _ = mainViewModel.InitializeAsync();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        _cloud?.Dispose();
        _trayService?.Dispose();
        _singleInstanceGuard?.Dispose();
        base.OnExit(e);
    }
}
