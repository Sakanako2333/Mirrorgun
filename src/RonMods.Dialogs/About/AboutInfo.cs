namespace RonMods.Dialogs;

/// <param name="CanCheckUpdates">This kind of run can look for a new version of the program.</param>
public sealed record AboutInfo(string Version, Uri ReleasePage, Uri SourcePage, bool CanCheckUpdates);
