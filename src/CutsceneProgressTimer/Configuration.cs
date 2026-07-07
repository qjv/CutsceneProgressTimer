using Dalamud.Configuration;

namespace CutsceneProgressTimer;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 6;

    public bool Enabled { get; set; } = true;

    public bool ShowOutsideKnownDurations { get; set; } = true;

    public float OverlayHeight { get; set; } = 34f;

    public List<DutyDurationSet> DutyDurations { get; set; } =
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

    public List<ObservedCutscene> RecentObservedCutscenes { get; set; } = [];
}

[Serializable]
public sealed class DutyDurationSet
{
    public uint TerritoryType { get; set; }

    public string DutyName { get; set; } = string.Empty;

    public List<double> CutsceneSeconds { get; set; } = [];
}

[Serializable]
public sealed class ObservedCutscene
{
    public DateTimeOffset EndedAtUtc { get; set; }

    public uint TerritoryType { get; set; }

    public string DutyName { get; set; } = string.Empty;

    public int CutsceneIndex { get; set; }

    public double Seconds { get; set; }
}

public static class DutyIds
{
    public const uint CastrumMeridianum = 1043;
    public const uint Praetorium = 1044;
    public const uint PortaDecumana = 1048;
}
