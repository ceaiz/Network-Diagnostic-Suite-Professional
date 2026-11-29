namespace NetworkDiagnostic.Visualization.Controls;

/// <summary>
/// The user-selectable chart representation. Moved out of the legacy
/// ChartView in v3.0.0 — the enum is part of the persisted view state
/// (<see cref="ChartViewStateStore"/>), so its values must not change.
/// </summary>
public enum ChartKind { Line, Area, Bar, StepLine, Gauge }

/// <summary>An event marker on a time chart (v2.8.0 item 14): a disconnect,
/// a spike, any moment the chart should flag at a timestamp. Moved out of
/// the legacy ChartView in v3.0.0; ViewModels expose these, so the type
/// identity must not change.</summary>
public sealed record ChartEventMarker(DateTimeOffset Time, string Label);

/// <summary>A single timestamped measurement. Moved out of the legacy
/// ChartView in v3.0.0; ViewModels expose these, so the type identity
/// must not change.</summary>
public sealed record TimePoint(DateTimeOffset Time, double Value);

/// <summary>A named series of timestamped measurements. Moved out of
/// the legacy ChartView in v3.0.0; ViewModels expose these, so the type
/// identity must not change.</summary>
public sealed record TimeSeries(string Label, IReadOnlyList<TimePoint> Points);
