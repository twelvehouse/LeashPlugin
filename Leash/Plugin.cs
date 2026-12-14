using Dalamud.Game.Command;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Hooking;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System;
using System.Diagnostics;

namespace Leash;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/leash";
    private const string UpdateBonePhysicsSig = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 56 48 83 EC ?? 48 8B 59 ?? 45 33 E4";
    private const float MaxStep = 0.1f;

    private delegate nint UpdateBonePhysicsDelegate(nint a1);
    private readonly Hook<UpdateBonePhysicsDelegate> _hook;

    private readonly ICommandManager _commands;
    private readonly IContextMenu _contextMenu;
    private readonly IClientState _clientState;
    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly WindowSystem _windows = new("Leash");
    private readonly LeashWindow _leashWindow;
    private readonly SettingsWindow _settingsWindow;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _wasGPosing;

    public IDalamudPluginInterface PluginInterface { get; }
    public IObjectTable Objects { get; }
    public ITargetManager Targets { get; }
    public Configuration Config { get; }
    public LeashManager Manager { get; }
    public bool IsGPosing => _clientState.IsGPosing;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IContextMenu contextMenu, IObjectTable objects,
        ITargetManager targets, IClientState clientState, IFramework framework, IGameInteropProvider hooking, ISigScanner scanner, IPluginLog log)
    {
        PluginInterface = pluginInterface;
        Objects = objects;
        Targets = targets;
        _commands = commands;
        _contextMenu = contextMenu;
        _clientState = clientState;
        _framework = framework;
        _log = log;

        Config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Migrate();
        Manager = new LeashManager(pluginInterface, objects, Config, log);

        _leashWindow = new LeashWindow(this);
        _settingsWindow = new SettingsWindow(this);
        _windows.AddWindow(_leashWindow);
        _windows.AddWindow(_settingsWindow);
        pluginInterface.UiBuilder.DisableGposeUiHide = true;
        pluginInterface.UiBuilder.Draw += _windows.Draw;
        pluginInterface.UiBuilder.OpenMainUi += _leashWindow.OpenNew;
        pluginInterface.UiBuilder.OpenConfigUi += _settingsWindow.Toggle;

        commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open the leash window. /leash settings | clear" });
        contextMenu.OnMenuOpened += OnMenuOpened;
        clientState.TerritoryChanged += OnTerritoryChanged;
        clientState.Logout += OnLogout;
        framework.Update += OnFrameworkUpdate;

        _hook = hooking.HookFromAddress<UpdateBonePhysicsDelegate>(scanner.ScanText(UpdateBonePhysicsSig), UpdateBonePhysicsDetour);
        _hook.Enable();
    }

    public void SaveConfig() => PluginInterface.SavePluginConfig(Config);

    public void RememberDefaults(Chain chain)
    {
        Config.StartDefaults = chain.StartSettings.Clone();
        Config.EndDefaults = chain.EndSettings.Clone();
        Config.LengthDefault = chain.SlackLength;
        Config.HideDistanceDefault = chain.HideDistance;
        Config.PresetDefault = chain.Preset.Name;
        SaveConfig();
    }

    private void OnCommand(string command, string args)
    {
        switch(args.Trim())
        {
            case "settings":
                _settingsWindow.Toggle();
                break;
            case "clear":
                Manager.Clear();
                break;
            default:
                _leashWindow.OpenNew();
                break;
        }
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if(args.MenuType != ContextMenuType.Default || args.Target is not MenuTargetDefault { TargetObject: { } target })
            return;
        if(target.Address == Objects.LocalPlayer?.Address || !Skeletons.IsHumanoid(target))
            return;

        var chain = Manager.Find(target);
        args.AddMenuItem(new MenuItem
        {
            Name = chain == null ? "Leash" : "Unleash",
            PrefixChar = 'L',
            OnClicked = _ =>
            {
                if(chain == null)
                    _leashWindow.OpenFor(target);
                else
                    Manager.Remove(chain);
            },
        });
    }

    // Actors are swapped for GPose copies when GPose starts and back when it ends, so chains do not carry over.
    private void OnFrameworkUpdate(IFramework framework)
    {
        if(_clientState.IsGPosing == _wasGPosing)
            return;
        _wasGPosing = _clientState.IsGPosing;
        Manager.Clear();
    }

    private nint UpdateBonePhysicsDetour(nint a1)
    {
        var result = _hook.Original(a1);
        var dt = (float)_clock.Elapsed.TotalSeconds;
        _clock.Restart();
        try
        {
            Manager.UpdateAfterSkeletons(Math.Min(dt, MaxStep));
        }
        catch(Exception e)
        {
            _log.Error(e, "[Leash] update failed; clearing chains");
            Manager.Clear();
        }
        return result;
    }

    private void OnTerritoryChanged(uint territory) => Manager.Clear();

    private void OnLogout(int type, int code) => Manager.Clear();

    public void Dispose()
    {
        _hook.Dispose();
        _framework.Update -= OnFrameworkUpdate;
        _clientState.TerritoryChanged -= OnTerritoryChanged;
        _clientState.Logout -= OnLogout;
        _contextMenu.OnMenuOpened -= OnMenuOpened;
        _commands.RemoveHandler(Command);
        PluginInterface.UiBuilder.Draw -= _windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= _leashWindow.OpenNew;
        PluginInterface.UiBuilder.OpenConfigUi -= _settingsWindow.Toggle;
        _windows.RemoveAllWindows();
        Manager.Dispose();
    }
}
