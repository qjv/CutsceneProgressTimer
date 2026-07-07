using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System.Numerics;

namespace CutsceneProgressTimer;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/cpt";
    private const double DefaultCutsceneSeconds = 90d;

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IFramework framework;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly Configuration configuration;

    private CutsceneSession? currentSession;
    private DateTimeOffset? pendingCutsceneEndAtUtc;
    private uint lastTerritoryType;
    private int nextCutsceneIndex;
    private bool wasInCutscene;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        ICondition condition,
        IFramework framework,
        IChatGui chatGui,
        IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.clientState = clientState;
        this.condition = condition;
        this.framework = framework;
        this.chatGui = chatGui;
        this.log = log;
        this.configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.MigrateConfiguration();

        this.pluginInterface.UiBuilder.DisableAutomaticUiHide = true;
        this.pluginInterface.UiBuilder.Draw += this.Draw;
        this.pluginInterface.UiBuilder.OpenConfigUi += this.OpenConfigUi;
        this.pluginInterface.UiBuilder.OpenMainUi += this.OpenConfigUi;
        this.framework.Update += this.OnFrameworkUpdate;
        this.commandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Cutscene Progress Timer: /cpt, /cpt reset, /cpt status, /cpt debug. Active while the plugin is loaded.",
            ShowInHelp = true,
        });
    }

    public void Dispose()
    {
        this.commandManager.RemoveHandler(CommandName);
        this.framework.Update -= this.OnFrameworkUpdate;
        this.pluginInterface.UiBuilder.OpenConfigUi -= this.OpenConfigUi;
        this.pluginInterface.UiBuilder.OpenMainUi -= this.OpenConfigUi;
        this.pluginInterface.UiBuilder.Draw -= this.Draw;
    }

    private void OnCommand(string command, string arguments)
    {
        var args = arguments.Trim();
        if (args.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            this.configuration.Enabled = true;
            this.SaveConfiguration();
            this.PrintInfo("Loaded and active. The overlay appears automatically during tracked cutscenes.");
            return;
        }

        if (args.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            this.PrintInfo("This plugin is always active while loaded. Disable or unload it from /xlplugins to stop it.");
            return;
        }

        if (args.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            this.ResetCurrentDutyState();
            this.PrintInfo("Reset current duty cutscene counter.");
            return;
        }

        if (args.Equals("status", StringComparison.OrdinalIgnoreCase) || args.Length == 0)
        {
            this.PrintStatus();
            return;
        }

        if (args.Equals("debug", StringComparison.OrdinalIgnoreCase))
        {
            this.PrintDebug();
            return;
        }

        this.PrintError("Usage: /cpt, /cpt status, /cpt reset, /cpt debug.");
    }

    private void Draw()
    {
        if (this.currentSession is not { } session)
            return;

        if (!session.ShowOverlay)
            return;

        this.DrawOverlay(session);
    }

    private void OpenConfigUi()
    {
        this.PrintStatus();
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        this.UpdateState();
    }

    private void UpdateState()
    {
        var now = DateTimeOffset.UtcNow;
        var territoryType = this.clientState.TerritoryType;
        if (territoryType != this.lastTerritoryType)
        {
            this.lastTerritoryType = territoryType;
            this.nextCutsceneIndex = 0;
            this.currentSession = null;
            this.pendingCutsceneEndAtUtc = null;
            this.wasInCutscene = false;
        }

        if (!IsTrackedTerritory(territoryType))
        {
            this.currentSession = null;
            this.pendingCutsceneEndAtUtc = null;
            this.wasInCutscene = false;
            return;
        }

        var isInCutscene = this.IsInCutscene();
        if (isInCutscene)
            this.pendingCutsceneEndAtUtc = null;

        if (isInCutscene && !this.wasInCutscene)
            this.StartCutscene(territoryType);

        if (!isInCutscene && this.wasInCutscene)
            this.pendingCutsceneEndAtUtc = now;

        if (!isInCutscene && this.pendingCutsceneEndAtUtc is { } pendingEnd && now - pendingEnd >= TimeSpan.FromSeconds(0.25))
        {
            this.FinishCutscene(pendingEnd);
            this.pendingCutsceneEndAtUtc = null;
        }

        this.wasInCutscene = isInCutscene;
    }

    private bool IsInCutscene()
    {
        return this.condition[ConditionFlag.WatchingCutscene]
            || this.condition[ConditionFlag.WatchingCutscene78]
            || this.condition[ConditionFlag.OccupiedInCutSceneEvent];
    }

    private void StartCutscene(uint territoryType)
    {
        var duty = this.GetDutyDurationSet(territoryType);
        var index = this.nextCutsceneIndex++;
        var configuredSeconds = duty is not null && index < duty.CutsceneSeconds.Count
            ? duty.CutsceneSeconds[index]
            : (double?)null;
        var showOverlay = configuredSeconds is null || configuredSeconds.Value > 0;
        var estimatedSeconds = configuredSeconds ?? DefaultCutsceneSeconds;
        if (showOverlay && estimatedSeconds <= 0)
            estimatedSeconds = DefaultCutsceneSeconds;
        if (!showOverlay)
            estimatedSeconds = 0;

        this.currentSession = new CutsceneSession(
            territoryType,
            GetDutyName(territoryType),
            index,
            DateTimeOffset.UtcNow,
            TimeSpan.FromSeconds(estimatedSeconds),
            showOverlay);
    }

    private void FinishCutscene(DateTimeOffset endedAtUtc)
    {
        if (this.currentSession is not { } session)
            return;

        var elapsed = endedAtUtc - session.StartedAtUtc;
        if (session.ShowOverlay && elapsed.TotalSeconds >= 3)
        {
            this.SaveObservedDuration(session, elapsed);
            this.SaveRecentObservation(session, elapsed, endedAtUtc);
        }

        this.currentSession = null;
    }

    private void DrawOverlay(CutsceneSession session)
    {
        var elapsed = DateTimeOffset.UtcNow - session.StartedAtUtc;
        var estimate = session.EstimatedDuration;
        var remaining = estimate - elapsed;
        var fraction = estimate.TotalSeconds <= 0
            ? 0f
            : Math.Clamp((float)(elapsed.TotalSeconds / estimate.TotalSeconds), 0f, 0.995f);

        var timeText = remaining.TotalSeconds >= 0
            ? $"{remaining:mm\\:ss} left"
            : $"+{elapsed - estimate:mm\\:ss} over";
        var label = $"{session.DutyName} cutscene {session.CutsceneIndex + 1} - {timeText}";

        var viewport = ImGui.GetMainViewport();
        var height = Math.Max(24f, this.configuration.OverlayHeight);
        var padding = 6f;
        var barHeight = Math.Max(12f, height - (padding * 2));
        var topLeft = viewport.Pos + new Vector2(0, 0);
        var bottomRight = topLeft + new Vector2(viewport.Size.X, height);
        var barTopLeft = topLeft + new Vector2(padding, padding);
        var barBottomRight = bottomRight - new Vector2(padding, padding);
        var fillBottomRight = new Vector2(
            barTopLeft.X + ((barBottomRight.X - barTopLeft.X) * fraction),
            barTopLeft.Y + barHeight);

        var drawList = ImGui.GetForegroundDrawList();
        drawList.AddRectFilled(topLeft, bottomRight, ImGui.GetColorU32(new Vector4(0.02f, 0.025f, 0.03f, 0.82f)));
        drawList.AddRectFilled(barTopLeft, barBottomRight, ImGui.GetColorU32(new Vector4(0.04f, 0.05f, 0.06f, 0.95f)), 3f);
        drawList.AddRectFilled(barTopLeft, fillBottomRight, ImGui.GetColorU32(new Vector4(0.18f, 0.67f, 0.86f, 1f)), 3f);
        drawList.AddRect(barTopLeft, barBottomRight, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.28f)), 3f);

        var textSize = ImGui.CalcTextSize(label);
        var textPos = topLeft + new Vector2(
            Math.Max(padding, (viewport.Size.X - textSize.X) * 0.5f),
            Math.Max(2f, (height - textSize.Y) * 0.5f));
        drawList.AddText(textPos + new Vector2(1, 1), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.85f)), label);
        drawList.AddText(textPos, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)), label);
    }

    private void SaveObservedDuration(CutsceneSession session, TimeSpan elapsed)
    {
        var duty = this.GetOrCreateDutyDurationSet(session.TerritoryType);
        while (duty.CutsceneSeconds.Count <= session.CutsceneIndex)
            duty.CutsceneSeconds.Add(DefaultCutsceneSeconds);

        var oldSeconds = duty.CutsceneSeconds[session.CutsceneIndex];
        var observedSeconds = Math.Round(elapsed.TotalSeconds, 1);
        duty.CutsceneSeconds[session.CutsceneIndex] = oldSeconds <= 0
            ? observedSeconds
            : Math.Round((oldSeconds * 0.35) + (observedSeconds * 0.65), 1);

        this.SaveConfiguration();
        this.log.Debug(
            "Observed {Duty} cutscene {Index}: {ObservedSeconds}s, new estimate {EstimateSeconds}s",
            session.DutyName,
            session.CutsceneIndex + 1,
            observedSeconds,
            duty.CutsceneSeconds[session.CutsceneIndex]);
    }

    private void PrintStatus()
    {
        var territoryType = this.clientState.TerritoryType;
        var tracked = IsTrackedTerritory(territoryType);
        var state = this.currentSession is { } session
            ? $"{session.DutyName} cutscene {session.CutsceneIndex + 1}{(session.ShowOverlay ? string.Empty : " (hidden/skippable)")}, started {(DateTimeOffset.UtcNow - session.StartedAtUtc):mm\\:ss} ago"
            : tracked
                ? $"{GetDutyName(territoryType)}, waiting for cutscene {this.nextCutsceneIndex + 1}"
                : $"not in a tracked MSQ roulette duty, territory {territoryType}";

        this.PrintInfo($"Loaded; {state}.");
    }

    private void ResetCurrentDutyState()
    {
        this.nextCutsceneIndex = 0;
        this.currentSession = null;
        this.pendingCutsceneEndAtUtc = null;
        this.wasInCutscene = this.IsInCutscene();
    }

    private void SaveRecentObservation(CutsceneSession session, TimeSpan elapsed, DateTimeOffset endedAtUtc)
    {
        this.configuration.RecentObservedCutscenes.Add(new ObservedCutscene
        {
            EndedAtUtc = endedAtUtc,
            TerritoryType = session.TerritoryType,
            DutyName = session.DutyName,
            CutsceneIndex = session.CutsceneIndex,
            Seconds = Math.Round(elapsed.TotalSeconds, 1),
        });

        if (this.configuration.RecentObservedCutscenes.Count > 30)
            this.configuration.RecentObservedCutscenes.RemoveRange(0, this.configuration.RecentObservedCutscenes.Count - 30);

        this.SaveConfiguration();
    }

    private void MigrateConfiguration()
    {
        if (this.configuration.Version < 6)
        {
            this.configuration.DutyDurations = CreateDefaultDutyDurations();
            this.configuration.Version = 6;
        }

        this.EnsureDefaultDurations();
    }

    private void EnsureDefaultDurations()
    {
        _ = this.GetOrCreateDutyDurationSet(DutyIds.CastrumMeridianum);
        _ = this.GetOrCreateDutyDurationSet(DutyIds.Praetorium);
        _ = this.GetOrCreateDutyDurationSet(DutyIds.PortaDecumana);
        this.SaveConfiguration();
    }

    private void PrintDebug()
    {
        this.PrintStatus();

        foreach (var duty in this.configuration.DutyDurations.OrderBy(duty => duty.TerritoryType))
        {
            var estimates = duty.CutsceneSeconds.Count == 0
                ? "none"
                : string.Join(", ", duty.CutsceneSeconds.Select((seconds, index) => $"{index + 1}:{seconds:0.#}s"));
            this.PrintInfo($"Defaults {duty.DutyName} ({duty.TerritoryType}): {estimates}");
        }

        var recent = this.configuration.RecentObservedCutscenes
            .OrderBy(item => item.EndedAtUtc)
            .TakeLast(12)
            .Select(item => $"{item.EndedAtUtc:HH:mm:ss} {item.DutyName} {item.CutsceneIndex + 1}={item.Seconds:0.#}s")
            .ToList();
        this.PrintInfo("Recent observed: " + (recent.Count == 0 ? "none yet" : string.Join("; ", recent)));
    }

    private static List<DutyDurationSet> CreateDefaultDutyDurations()
    {
        return
        [
            new()
            {
                TerritoryType = DutyIds.CastrumMeridianum,
                DutyName = "Castrum Meridianum",
                CutsceneSeconds = [13.9, 111.7],
            },
            new()
            {
                TerritoryType = DutyIds.Praetorium,
                DutyName = "the Praetorium",
                CutsceneSeconds = [67, 183.4, 105, 236.7, 100.7, 276.4],
            },
            new()
            {
                TerritoryType = DutyIds.PortaDecumana,
                DutyName = "the Porta Decumana",
                CutsceneSeconds = [0, 279.4],
            },
        ];
    }

    private DutyDurationSet GetOrCreateDutyDurationSet(uint territoryType)
    {
        var existing = this.GetDutyDurationSet(territoryType);
        if (existing is not null)
            return existing;

        var created = new DutyDurationSet
        {
            TerritoryType = territoryType,
            DutyName = GetDutyName(territoryType),
        };
        this.configuration.DutyDurations.Add(created);
        return created;
    }

    private DutyDurationSet? GetDutyDurationSet(uint territoryType)
    {
        return this.configuration.DutyDurations.FirstOrDefault(duty => duty.TerritoryType == territoryType);
    }

    private void SaveConfiguration()
    {
        this.pluginInterface.SavePluginConfig(this.configuration);
    }

    private void PrintInfo(string message)
    {
        this.chatGui.Print($"[Cutscene Progress Timer] {message}");
    }

    private void PrintError(string message)
    {
        this.chatGui.PrintError($"[Cutscene Progress Timer] {message}");
    }

    private static bool IsTrackedTerritory(uint territoryType)
    {
        return territoryType is DutyIds.CastrumMeridianum or DutyIds.Praetorium or DutyIds.PortaDecumana;
    }

    private static string GetDutyName(uint territoryType)
    {
        return territoryType switch
        {
            DutyIds.CastrumMeridianum => "Castrum Meridianum",
            DutyIds.Praetorium => "the Praetorium",
            DutyIds.PortaDecumana => "the Porta Decumana",
            _ => $"territory {territoryType}",
        };
    }

    private sealed record CutsceneSession(
        uint TerritoryType,
        string DutyName,
        int CutsceneIndex,
        DateTimeOffset StartedAtUtc,
        TimeSpan EstimatedDuration,
        bool ShowOverlay);
}
