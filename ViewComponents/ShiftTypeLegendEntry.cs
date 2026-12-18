namespace ShiftManager.ViewComponents;

/// <summary>
/// Plan 11 (A2, A.3.7): one entry of the colour key of a calendar page: the shift type's localized name and its colour
/// (<see cref="Color"/> is an upper-case strict <c>#RRGGBB</c> when a page builder made it; the partial re-checks it).
/// </summary>
public sealed record ShiftTypeLegendEntry(string Name, string Color);
