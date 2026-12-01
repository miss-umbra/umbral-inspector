using Dalamud.Extensions.MicrosoftLogging;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UmbraInspector.Database;
using UmbraInspector.GUI;
using UmbraInspector.GUI.MainWindowTab;
using UmbraInspector.Handlers;
using UmbraInspector.Properties;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace UmbraInspector;

public sealed class Plugin : IDalamudPlugin
{
    public const string DatabaseFileName = "UmbraInspector.data.sqlite3";
    private readonly string _sqliteConnectionString;
    public static ServiceProvider? _serviceProvider;
    private readonly ICommandManager _commandManager;
    private readonly IClientState _clientState;

    [PluginService] internal static IContextMenu ContextMenu { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notification { get; private set; } = null!;

    internal static IDataManager DataManager { get; set; } = null!;
    internal static IGameGui _gameGui { get; set; } = null!;
    internal static ITargetManager TargetManager { get; set; } = null!;
    internal static Plugin Instance { get; private set; } = null!;

    public Configuration Configuration { get; }
    public SettingsWindow ConfigWindow;
    public MainWindow MainWindow;
    public WorldSelectorWindow WorldSelectorWindow;
    public NearbyPlayersWindow NearbyPlayersWindow;
    public PeepingTomWindow PeepingTomWindow;
    public CategoryTagManagerWindow CategoryTagManagerWindow;

    private readonly Dictionary<ulong, DetailsWindow> _detailsWindows = new();
    private readonly List<ulong> _pendingOpenDetails = new();

    private readonly Dictionary<string, FreeCompanyDetailsWindow> _fcWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PendingFcOpen> _pendingOpenFcs = new();

    private readonly record struct PendingFcOpen(string Key, ulong FcId, string Tag, ushort? WorldId, PersistenceContext.FcTrackKind Kind);

    internal WindowSystem ws;
    internal IDalamudPluginInterface _pluginInterface { get; }

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IGameGui gameGui,
        IChatGui chatGui,
        IGameInteropProvider gameInteropProvider,
        IAddonLifecycle addonLifecycle,
        ICommandManager commandManager,
        IDataManager dataManager,
        ITargetManager targetManager,
        IObjectTable objectTable,
        IMarketBoard marketBoard,
        IPluginLog pluginLog,
        IContextMenu contextMenu,
        ITextureProvider textureProvider,
        INamePlateGui namePlateGui,
        IPartyList partyList,
        ICondition condition)
    {
        Instance = this;
        ServiceCollection serviceCollection = new();
        serviceCollection.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace)
            .ClearProviders()
            .AddDalamudLogger(pluginLog)
            .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning));
        serviceCollection.AddSingleton<IDalamudPlugin>(this);
        serviceCollection.AddSingleton(pluginInterface);
        serviceCollection.AddSingleton(framework);
        serviceCollection.AddSingleton(clientState);
        serviceCollection.AddSingleton(playerState);
        serviceCollection.AddSingleton(gameGui);
        serviceCollection.AddSingleton(chatGui);
        serviceCollection.AddSingleton(gameInteropProvider);
        serviceCollection.AddSingleton(addonLifecycle);
        serviceCollection.AddSingleton(commandManager);
        serviceCollection.AddSingleton(dataManager);
        serviceCollection.AddSingleton(targetManager);
        serviceCollection.AddSingleton(objectTable);
        serviceCollection.AddSingleton(marketBoard);
        serviceCollection.AddSingleton(textureProvider);
        serviceCollection.AddSingleton(namePlateGui);
        serviceCollection.AddSingleton(partyList);
        serviceCollection.AddSingleton(condition);

        serviceCollection.AddSingleton<PersistenceContext>();
        serviceCollection.AddSingleton<SoundPlayerService>();
        serviceCollection.AddSingleton<PeepingTomHandler>();
        serviceCollection.AddSingleton<ProximityAlertHandler>();
        serviceCollection.AddSingleton<NameplateHandler>();
        serviceCollection.AddSingleton<MarketBoardOfferingsHandler>();
        serviceCollection.AddSingleton<MarketBoardUiHandler>();
        serviceCollection.AddSingleton<CWLSHandler>();
        serviceCollection.AddSingleton<ObjectTableHandler>();
        serviceCollection.AddSingleton<FreeCompanyHandler>();
        serviceCollection.AddSingleton<GameHooks>();

        Configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        if (string.IsNullOrWhiteSpace(Configuration.Language.ToString()))
        {
            if (CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "tr")
            {
                Loc.Culture = new CultureInfo("tr");
                Configuration.Language = Configuration.LanguageEnum.tr;
            }
            else
            {
                Loc.Culture = new CultureInfo("en");
                Configuration.Language = Configuration.LanguageEnum.en;
            }
            pluginInterface.SavePluginConfig(Configuration);
        }
        else
        {
            Loc.Culture = new CultureInfo(Configuration.Language.ToString());
        }

        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _clientState = clientState;
        DataManager = dataManager;
        _gameGui = gameGui;
        TargetManager = targetManager;

        _sqliteConnectionString = PrepareSqliteDb(serviceCollection, pluginInterface.GetPluginConfigDirectory());
        _serviceProvider = serviceCollection.BuildServiceProvider();

        InitializeDatabase(_serviceProvider);
        InitializeRequiredServices(_serviceProvider);
        LodestonePortraitService.Initialize(pluginInterface.GetPluginConfigDirectory(), _serviceProvider.GetService<ILogger<Plugin>>());
        LodestoneCrestService.Initialize(pluginInterface.GetPluginConfigDirectory(), _serviceProvider.GetService<ILogger<Plugin>>());
        if (Configuration.AutoPurgeEmptyEncounters)
            _ = System.Threading.Tasks.Task.Run(PersistenceContext.PurgeEmptyEncounters);
        _ = System.Threading.Tasks.Task.Run(PlayerTrackImporter.SyncStylesIfMissingAsync);
        _ = System.Threading.Tasks.Task.Run(EchoVaultImporter.SyncConfirmedAltsIfAvailableAsync);

        Handlers.ContextMenu.Enable();

        ws = new();
        MainWindow = new();
        WorldSelectorWindow = new();
        ConfigWindow = new();
        NearbyPlayersWindow = new();
        PeepingTomWindow = new();
        CategoryTagManagerWindow = new();

        ws.AddWindow(MainWindow);
        ws.AddWindow(WorldSelectorWindow);
        ws.AddWindow(ConfigWindow);
        ws.AddWindow(NearbyPlayersWindow);
        ws.AddWindow(PeepingTomWindow);
        ws.AddWindow(CategoryTagManagerWindow);

        _clientState.Login += OnLogin;
        pluginInterface.UiBuilder.Draw += DrawUi;
        pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += ConfigWindow.Toggle;

        _commandManager.AddHandler("/ps", new CommandInfo(ProcessCommand)
        {
            HelpMessage = Loc.CmOpenUI
        });
    }

    public void OpenDetailsWindow(ulong contentId)
    {
        if (contentId == 0)
            return;

        lock (_pendingOpenDetails)
        {
            if (!_pendingOpenDetails.Contains(contentId))
                _pendingOpenDetails.Add(contentId);
        }
    }

    internal void OpenFreeCompanyWindow(ulong fcId, string? tag, ushort? worldId, PersistenceContext.FcTrackKind kind)
    {
        string cleanTag = (tag ?? string.Empty).Trim();
        if (fcId == 0 && string.IsNullOrEmpty(cleanTag))
            return;

        string key = fcId != 0
            ? $"id_{fcId}"
            : $"tag_{kind}_{cleanTag}_{worldId ?? 0}";

        lock (_pendingOpenFcs)
        {
            _pendingOpenFcs.RemoveAll(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            _pendingOpenFcs.Add(new PendingFcOpen(key, fcId, cleanTag, worldId, kind));
        }
    }

    public void OpenFreeCompanyWindowByTag(ulong? fcId, string? tag, ushort? worldId)
    {
        if (fcId is > 0)
        {
            OpenFreeCompanyWindow(fcId.Value, tag, worldId, PersistenceContext.FcTrackKind.Solid);
            return;
        }

        string cleanTag = (tag ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanTag))
            return;

        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var resolved = PersistenceContext.ResolveFreeCompanyLookup(fcId, cleanTag, worldId);
            OpenFreeCompanyWindow(resolved.FcId, resolved.Tag, resolved.WorldId, resolved.Kind);
        });
    }

    private volatile bool _refreshOpenDetailsPending;

    public void RefreshOpenDetailsWindows()
    {
        _refreshOpenDetailsPending = true;
    }

    public void NotifyDetailsWindowsLanguageChanged()
    {
        foreach (var win in _detailsWindows.Values)
        {
            win.LanguageChanged();
        }
    }

    private void DrawUi()
    {
        // Clean up any closed DetailsWindow instances before drawing
        if (_detailsWindows.Count > 0)
        {
            List<ulong>? toRemove = null;
            foreach (var (cid, win) in _detailsWindows)
            {
                if (!win.IsOpen)
                {
                    toRemove ??= new List<ulong>();
                    toRemove.Add(cid);
                }
            }

            if (toRemove != null)
            {
                foreach (ulong cid in toRemove)
                {
                    if (_detailsWindows.Remove(cid, out var win))
                    {
                        ws.RemoveWindow(win);
                        win.Dispose();
                    }
                }
            }
        }

        // Process any pending refresh of open DetailsWindow instances safely on the UI thread
        if (_refreshOpenDetailsPending)
        {
            _refreshOpenDetailsPending = false;
            foreach (var win in _detailsWindows.Values)
            {
                if (win.IsOpen)
                    win.OpenDetailedPlayerWindow(win.SelectedPlayerContentId);
            }
        }

        // Open any queued DetailsWindow requests safely before ws.Draw()
        List<ulong>? toOpen = null;
        lock (_pendingOpenDetails)
        {
            if (_pendingOpenDetails.Count > 0)
            {
                toOpen = new List<ulong>(_pendingOpenDetails);
                _pendingOpenDetails.Clear();
            }
        }

        if (toOpen != null)
        {
            foreach (ulong cid in toOpen)
            {
                if (_detailsWindows.TryGetValue(cid, out var existing))
                {
                    existing.IsOpen = true;
                    existing.OpenDetailedPlayerWindow(cid);
                }
                else
                {
                    var win = new DetailsWindow(cid);
                    _detailsWindows[cid] = win;
                    ws.AddWindow(win);
                    win.IsOpen = true;
                    win.OpenDetailedPlayerWindow(cid);
                }
            }
        }

        // Clean up any closed FreeCompanyDetailsWindow instances before drawing
        if (_fcWindows.Count > 0)
        {
            List<string>? toRemoveFc = null;
            foreach (var (key, win) in _fcWindows)
            {
                if (!win.IsOpen)
                {
                    toRemoveFc ??= new List<string>();
                    toRemoveFc.Add(key);
                }
            }

            if (toRemoveFc != null)
            {
                foreach (string key in toRemoveFc)
                {
                    if (_fcWindows.Remove(key, out var win))
                    {
                        ws.RemoveWindow(win);
                        win.Dispose();
                    }
                }
            }
        }

        // Open any queued FreeCompanyDetailsWindow requests safely before ws.Draw()
        List<PendingFcOpen>? toOpenFc = null;
        lock (_pendingOpenFcs)
        {
            if (_pendingOpenFcs.Count > 0)
            {
                toOpenFc = new List<PendingFcOpen>(_pendingOpenFcs);
                _pendingOpenFcs.Clear();
            }
        }

        if (toOpenFc != null)
        {
            foreach (var req in toOpenFc)
            {
                if (_fcWindows.TryGetValue(req.Key, out var existing))
                {
                    existing.IsOpen = true;
                    existing.Reload(req.FcId, req.Tag, req.WorldId, req.Kind);
                }
                else
                {
                    var win = new FreeCompanyDetailsWindow(req.Key, req.FcId, req.Tag, req.WorldId, req.Kind);
                    _fcWindows[req.Key] = win;
                    ws.AddWindow(win);
                    win.IsOpen = true;
                }
            }
        }

        _pluginInterface.UiBuilder.DisableCutsceneUiHide =
            (NearbyPlayersWindow.IsOpen && Configuration.NearbyShowInCutscene) ||
            (PeepingTomWindow.IsOpen && Configuration.PeepingTomShowInCutscene);

        ws.Draw();
        ToastPill.Draw();
    }

    private void OnLogin()
    {
        if (Configuration.NearbyOpenOnLogin)
            NearbyPlayersWindow.IsOpen = true;

        if (Configuration.PeepingTomOpenOnLogin)
        {
            if (Configuration.PeepingTomDetached || !Configuration.NearbyOpenOnLogin)
                PeepingTomWindow.OpenStandalone();
        }
    }

    private void OpenMainUi()
    {
        MainWindow.IsOpen = true;
    }

    private void ProcessCommand(string command, string arguments)
    {
        if (command == "/ps")
        {
            string arg = arguments.Trim();
            if (arg.Equals("nearby", StringComparison.OrdinalIgnoreCase))
            {
                NearbyPlayersWindow.Toggle();
            }
            else if (arg.Equals("peeping", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("targeters", StringComparison.OrdinalIgnoreCase))
            {
                if (PeepingTomWindow.IsOpen)
                    PeepingTomWindow.IsOpen = false;
                else
                    PeepingTomWindow.OpenStandalone();
            }
            else
            {
                MainWindow.IsOpen = true;
            }
        }
    }

    private static string PrepareSqliteDb(IServiceCollection serviceCollection, string pluginConfigDirectory)
    {
        Directory.CreateDirectory(pluginConfigDirectory);
        string connectionString = $"Data Source={Path.Join(pluginConfigDirectory, DatabaseFileName)}";
        serviceCollection.AddDbContext<RetainerTrackContext>(o => o.UseSqlite(connectionString));
        return connectionString;
    }

    private static void InitializeDatabase(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        using var dbContext = scope.ServiceProvider.GetRequiredService<RetainerTrackContext>();
        dbContext.InitializeSchema();
    }

    private static void InitializeRequiredServices(ServiceProvider serviceProvider)
    {
        serviceProvider.GetRequiredService<PersistenceContext>();
        serviceProvider.GetRequiredService<SoundPlayerService>();
        serviceProvider.GetRequiredService<PeepingTomHandler>();
        serviceProvider.GetRequiredService<ProximityAlertHandler>();
        serviceProvider.GetRequiredService<NameplateHandler>();
        serviceProvider.GetRequiredService<MarketBoardOfferingsHandler>();
        serviceProvider.GetRequiredService<MarketBoardUiHandler>();
        serviceProvider.GetRequiredService<CWLSHandler>();
        serviceProvider.GetRequiredService<ObjectTableHandler>();
        serviceProvider.GetRequiredService<FreeCompanyHandler>();
        serviceProvider.GetRequiredService<GameHooks>();
    }

    public void Dispose()
    {
        _commandManager.RemoveHandler("/ps");
        Handlers.ContextMenu.Disable();

        _clientState.Login -= OnLogin;
        _pluginInterface.UiBuilder.Draw -= DrawUi;
        _pluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        _pluginInterface.UiBuilder.OpenConfigUi -= ConfigWindow.Toggle;

        ws.RemoveAllWindows();
        ToastPill.Clear();
        LodestonePortraitService.Dispose();
        LodestoneCrestService.Dispose();
        MainWindow.Dispose();
        foreach (var win in _detailsWindows.Values)
            win.Dispose();
        _detailsWindows.Clear();
        foreach (var win in _fcWindows.Values)
            win.Dispose();
        _fcWindows.Clear();
        WorldSelectorWindow.Dispose();
        ConfigWindow.Dispose();
        NearbyPlayersWindow.Dispose();
        PeepingTomWindow.Dispose();
        CategoryTagManagerWindow.Dispose();

        _serviceProvider?.Dispose();

        using (SqliteConnection sqliteConnection = new(_sqliteConnectionString))
            SqliteConnection.ClearPool(sqliteConnection);
    }
}
