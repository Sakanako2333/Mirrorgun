namespace RonMods.Dialogs;

/// <param name="Language">The one language that goes into the zip; null when the mod has none.</param>
public sealed record ModExportDecision(string? Language);
