using System.Globalization;
using System.Text.Json;
using RonMods.Control;

namespace RonMods.Cli;

/// <summary>
/// Renders <see cref="ControlResponse"/> payloads as either indented JSON (--json)
/// or compact, terminal-friendly human-readable text.
/// </summary>
internal static class CliOutput
{
    public static void Render(
        string command,
        ControlResponse response,
        bool asJson,
        TextWriter? stdout = null,
        TextWriter? stderr = null)
    {
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        if (asJson)
        {
            outWriter.WriteLine(JsonSerializer.Serialize(response, ControlProtocol.IndentedJson));
            return;
        }

        if (!response.Ok)
        {
            RenderError(response, errWriter);
            return;
        }

        var modeTag = $"[{response.Mode}]";
        if (response.Data is not { ValueKind: JsonValueKind.Object } data)
        {
            outWriter.WriteLine($"{modeTag} {command}: OK");
            return;
        }

        switch (command.ToLowerInvariant())
        {
            case "ping":
                RenderPing(modeTag, data, outWriter);
                break;
            case "status":
            case "refresh":
                RenderStatus(modeTag, command, data, outWriter);
                break;
            case "list":
                RenderList(modeTag, data, outWriter);
                break;
            case "profiles":
                RenderProfiles(modeTag, data, outWriter);
                break;
            case "profile-switch":
                RenderProfileSwitch(modeTag, data, outWriter);
                break;
            case "profile-create":
                RenderProfileCreate(modeTag, data, outWriter);
                break;
            case "import":
                RenderImport(modeTag, data, outWriter);
                break;
            case "enable":
            case "disable":
            case "trust":
                RenderModBatch(modeTag, command, data, outWriter);
                break;
            case "order-move":
            case "order-set":
                RenderOrder(modeTag, command, data, outWriter);
                break;
            case "config":
                RenderConfig(modeTag, data, outWriter);
                break;
            case "remove":
                RenderRemove(modeTag, data, outWriter);
                break;
            case "preview":
                RenderPreview(modeTag, data, outWriter);
                break;
            case "apply":
                RenderApply(modeTag, data, outWriter);
                break;
            case "conflicts":
                RenderConflicts(modeTag, data, outWriter);
                break;
            case "health":
                RenderHealth(modeTag, data, outWriter);
                break;
            case "launch":
                RenderLaunch(modeTag, data, outWriter);
                break;
            case "restore":
                RenderRestore(modeTag, data, outWriter);
                break;
            default:
                outWriter.WriteLine($"{modeTag} {command}: OK");
                RenderFallbackObject(data, outWriter, indent: 2);
                break;
        }
    }

    private static void RenderError(ControlResponse response, TextWriter err)
    {
        var kind = string.IsNullOrWhiteSpace(response.ErrorKind) ? string.Empty : $" ({response.ErrorKind})";
        var msg = string.IsNullOrWhiteSpace(response.Error) ? "Unknown error." : response.Error;
        err.WriteLine($"[{response.Mode}] Error{kind}: {msg}");

        if (response.Data is not { ValueKind: JsonValueKind.Object } data)
            return;

        if (TryGetObj(data, "existingMod", out var existing))
        {
            err.WriteLine($"  Existing mod: {Str(existing, "name")} (id: {Str(existing, "id")}, folder: {Str(existing, "folder")})");
        }

        if (TryGetArray(data, "addedFiles", out var added) && added.GetArrayLength() > 0)
        {
            err.WriteLine("  User-added files:");
            foreach (var item in added.EnumerateArray())
                err.WriteLine($"    - {item.GetString()}");
        }

        foreach (var listProp in new[] { ("mods", "Left out mods"), ("tools", "Left out tools"), ("kept", "Kept in game") })
        {
            if (TryGetArray(data, listProp.Item1, out var arr) && arr.GetArrayLength() > 0)
            {
                err.WriteLine($"  {listProp.Item2}:");
                foreach (var item in arr.EnumerateArray())
                    err.WriteLine($"    - {item.GetString()}");
            }
        }
    }

    private static void RenderPing(string modeTag, JsonElement data, TextWriter w)
    {
        var version = Str(data, "appVersion") ?? "?";
        var pid = Int(data, "pid")?.ToString(CultureInfo.InvariantCulture) ?? "?";
        var ready = Bool(data, "ready") == true ? "ready" : "starting";
        w.WriteLine($"{modeTag} Mirrorgun v{version} (PID {pid}, {ready})");
        WriteField(w, "DataRoot", Str(data, "dataRoot"));
        WriteField(w, "LibraryRoot", Str(data, "libraryRoot"));
        WriteField(w, "GameRoot", Str(data, "gameRoot") ?? "(not detected)");
    }

    private static void RenderStatus(string modeTag, string command, JsonElement data, TextWriter w)
    {
        var heading = command.Equals("refresh", StringComparison.OrdinalIgnoreCase) ? "Refreshed" : "Status";
        w.WriteLine($"{modeTag} {heading}");

        if (Int(data, "runningUnpatchedGuiPid") is int guiPid)
        {
            var guiPath = Str(data, "runningUnpatchedGuiPath");
            var pathNote = string.IsNullOrWhiteSpace(guiPath) ? string.Empty : $" ({guiPath})";
            w.WriteLine($"  WARNING: Mirrorgun GUI PID {guiPid}{pathNote} is running without a control pipe (--force-headless override active).");
        }

        if (TryGetObj(data, "game", out var game))
        {
            var build = Str(game, "buildId");
            var running = Bool(data, "isGameRunning") == true ? " [GAME RUNNING]" : string.Empty;
            var buildSuffix = string.IsNullOrWhiteSpace(build) ? string.Empty : $" (build {build})";
            WriteField(w, "Game", $"{Str(game, "rootPath")}{buildSuffix}{running}");
        }
        else
        {
            var unreachable = Str(data, "unreachableGameFolder");
            WriteField(w, "Game", string.IsNullOrWhiteSpace(unreachable) ? "(not detected)" : $"(unreachable: {unreachable})");
        }

        WriteField(w, "Library", Str(data, "libraryRoot"));

        if (TryGetObj(data, "activeProfile", out var profile))
        {
            var profilesCount = Int(data, "profilesCount");
            var suffix = profilesCount is int pc ? $" (of {pc})" : string.Empty;
            WriteField(w, "Profile", $"{Str(profile, "name")} [{ShortId(Str(profile, "id"))}]{suffix}");
        }

        var enabled = Int(data, "modsEnabled") ?? 0;
        var total = Int(data, "modsTotal") ?? 0;
        var pending = Int(data, "pendingChanges") ?? 0;
        var needsApply = Bool(data, "needsApply") == true;
        var conflicts = Int(data, "conflictsCount") ?? 0;
        var comparing = Bool(data, "comparing") == true ? " (comparing...)" : string.Empty;
        WriteField(w, "Mods", $"{enabled} enabled / {total} total");
        WriteField(w, "Pending", needsApply ? $"{pending} step(s) pending apply" : "0 (in sync)");
        WriteField(w, "Conflicts", $"{conflicts}{comparing}");

        if (Bool(data, "comparisonFailed") == true)
            w.WriteLine("  WARNING: Game folder comparison failed; pending count may be incomplete.");

        var handPlaced = Int(data, "handPlaced") ?? 0;
        var asksForHandPlaced = Bool(data, "asksForHandPlaced") == true;
        var isVortexLocked = Bool(data, "isVortexLocked") == true;
        if (handPlaced > 0)
            WriteField(w, "HandPlaced", asksForHandPlaced ? $"{handPlaced} (decision required in GUI)" : handPlaced.ToString(CultureInfo.InvariantCulture));
        if (asksForHandPlaced)
        {
            w.WriteLine(handPlaced > 0
                ? $"  WARNING: {handPlaced} hand-placed mod(s) require a decision in the GUI before modifying or applying mods."
                : "  WARNING: Hand-placed mod migration decision is pending (game folder unavailable); write operations are locked.");
        }
        if (isVortexLocked)
            w.WriteLine("  WARNING: Vortex deployment detected in game folder; purge in Vortex before applying.");

        var toolParts = new List<string>();
        if (TryGetObj(data, "ue4ss", out var ue4ss))
        {
            var owner = Str(ue4ss, "owner") ?? "None";
            var ver = Str(ue4ss, "gameVersion") ?? Str(ue4ss, "loaderVersion");
            var lib = Bool(ue4ss, "hasLoaderInLibrary") == true ? "+lib" : string.Empty;
            toolParts.Add($"UE4SS={owner}{(ver is not null ? $"({ver})" : string.Empty)}{lib}");
        }
        if (TryGetObj(data, "ronbank", out var ronbank))
        {
            var st = Str(ronbank, "game") ?? "None";
            var lib = Bool(ronbank, "hasLoaderInLibrary") == true ? "+lib" : string.Empty;
            toolParts.Add($"ronbank={st}{lib}");
        }
        if (TryGetObj(data, "reShade", out var reshade))
        {
            var st = Str(reshade, "game") ?? "None";
            var lib = Bool(reshade, "hasCoreInLibrary") == true ? "+lib" : string.Empty;
            toolParts.Add($"ReShade={st}{lib}");
        }
        if (toolParts.Count > 0)
            WriteField(w, "Tools", string.Join(" | ", toolParts));

        RenderNotices(data, w);
    }

    private static void RenderList(string modeTag, JsonElement data, TextWriter w)
    {
        var count = Int(data, "count") ?? 0;
        var total = Int(data, "total") ?? count;
        var profileName = TryGetObj(data, "activeProfile", out var profile) ? Str(profile, "name") : null;
        var profileText = string.IsNullOrWhiteSpace(profileName) ? string.Empty : $" | profile: {profileName}";
        w.WriteLine($"{modeTag} Mods: {count} shown / {total} total{profileText}");

        if (!TryGetArray(data, "mods", out var mods) || mods.GetArrayLength() == 0)
        {
            w.WriteLine("  (none)");
            return;
        }

        w.WriteLine($"  {"ORD",4}  {"STATE",-5}  {"SYNC",-7}  {"ID",-8}  {"VER",-10}  NAME");
        foreach (var mod in mods.EnumerateArray())
        {
            var order = Int(mod, "order")?.ToString(CultureInfo.InvariantCulture) ?? "-";
            var enabled = Bool(mod, "enabled") == true ? "ON" : "OFF";
            var hasBlocked = TryGetObj(mod, "blocked", out _);
            var applied = hasBlocked ? "BLOCKED" : Bool(mod, "applied") == true ? "APPLIED" : "PENDING";
            var id = ShortId(Str(mod, "id"));
            var ver = Truncate(Str(mod, "version") ?? "-", 10);
            var name = Str(mod, "name") ?? Str(mod, "folder") ?? "?";

            var flags = new List<string>();
            if (Bool(mod, "needsTrust") == true) flags.Add("NEEDS-TRUST");
            if (Bool(mod, "asksFirst") == true) flags.Add("ASKS-FIRST");
            if (TryGetArray(mod, "choices", out var choices) && choices.GetArrayLength() > 0)
                flags.Add($"choices:{choices.GetArrayLength()}");
            if (TryGetArray(mod, "voices", out var voices) && voices.GetArrayLength() > 0)
                flags.Add($"voices:{voices.GetArrayLength()}");
            if (TryGetArray(mod, "overriddenBy", out var ob) && ob.GetArrayLength() > 0)
                flags.Add($"overridden-by:{ob.GetArrayLength()}");
            if (TryGetArray(mod, "overrides", out var ov) && ov.GetArrayLength() > 0)
                flags.Add($"overrides:{ov.GetArrayLength()}");

            var suffix = flags.Count > 0 ? $"  [{string.Join(", ", flags)}]" : string.Empty;
            w.WriteLine($"  {order,4}  {enabled,-5}  {applied,-7}  {id,-8}  {ver,-10}  {name}{suffix}");
        }
    }

    private static void RenderProfiles(string modeTag, JsonElement data, TextWriter w)
    {
        if (!TryGetArray(data, "profiles", out var profiles))
        {
            w.WriteLine($"{modeTag} Profiles: (none)");
            return;
        }

        w.WriteLine($"{modeTag} Profiles ({profiles.GetArrayLength()})");
        foreach (var p in profiles.EnumerateArray())
        {
            var mark = Bool(p, "active") == true ? "*" : " ";
            var id = ShortId(Str(p, "id"));
            var enabled = Int(p, "enabledCount") ?? 0;
            var modsCount = Int(p, "modsCount") ?? 0;
            var name = Str(p, "name") ?? "?";
            w.WriteLine($"  {mark} {id,-8}  {enabled,3}/{modsCount,-3} enabled  {name}");
        }
    }

    private static void RenderProfileSwitch(string modeTag, JsonElement data, TextWriter w)
    {
        var name = TryGetObj(data, "activeProfile", out var p) ? $"{Str(p, "name")} [{ShortId(Str(p, "id"))}]" : "?";
        var applied = Bool(data, "applied") == true ? "applied" : "not applied";
        var pending = Int(data, "pendingChanges") ?? 0;
        w.WriteLine($"{modeTag} Switched active profile to {name} ({applied}, {pending} pending).");
        RenderNotices(data, w);
    }

    private static void RenderProfileCreate(string modeTag, JsonElement data, TextWriter w)
    {
        var name = TryGetObj(data, "profile", out var p) ? $"{Str(p, "name")} [{ShortId(Str(p, "id"))}]" : "?";
        var switched = Bool(data, "switched") == true ? "active" : "inactive";
        var pending = Int(data, "pendingChanges") ?? 0;
        w.WriteLine($"{modeTag} Created profile {name} ({switched}, {pending} pending).");
    }

    private static void RenderImport(string modeTag, JsonElement data, TextWriter w)
    {
        if (Bool(data, "dryRun") == true)
        {
            w.WriteLine($"{modeTag} Import Dry-Run");
            WriteField(w, "SuggestedName", Str(data, "suggestedName"));
            WriteField(w, "Version", Str(data, "suggestedVersion"));
            if (TryGetObj(data, "existingMod", out var ex))
                WriteField(w, "ExistingMod", $"{Str(ex, "name")} [{ShortId(Str(ex, "id"))}] (relation: {Str(data, "relation")})");
            if (TryGetArray(data, "files", out var files))
                WriteField(w, "Files", files.GetArrayLength().ToString(CultureInfo.InvariantCulture));
            if (Bool(data, "hasGameDll") == true)
                w.WriteLine("  NOTE: Contains native game DLL (requires --trust-dll to enable/trust).");
            if (Bool(data, "canUseBundledLoader") == true)
                w.WriteLine("  NOTE: Contains bundled UE4SS loader (pass --use-bundled-loader to adopt).");

            if (TryGetArray(data, "variants", out var variants) && variants.GetArrayLength() > 0)
            {
                w.WriteLine("  Variants (--option <groupId>=<opt1,opt2>):");
                foreach (var v in variants.EnumerateArray())
                {
                    w.WriteLine($"    - {Str(v, "id")} ({Str(v, "mode")}): {Str(v, "title")}");
                    if (TryGetArray(v, "options", out var opts))
                    {
                        foreach (var o in opts.EnumerateArray())
                        {
                            var star = Bool(o, "selectedByDefault") == true ? "*" : " ";
                            w.WriteLine($"      {star} {Str(o, "id")}: {Str(o, "title")} ({Int(o, "filesCount") ?? 0} files)");
                        }
                    }
                }
            }

            if (TryGetArray(data, "voiceQuestions", out var voices) && voices.GetArrayLength() > 0)
            {
                w.WriteLine("  Voice Questions (--voice <questionId>=<charFolder>):");
                foreach (var q in voices.EnumerateArray())
                {
                    var def = Str(q, "default") ?? "(none)";
                    w.WriteLine($"    - {Str(q, "id")} (source: {Str(q, "sourceFolder")}, default: {def})");
                }
            }

            if (TryGetArray(data, "issues", out var issues) && issues.GetArrayLength() > 0)
            {
                w.WriteLine("  Issues:");
                foreach (var issue in issues.EnumerateArray())
                    w.WriteLine($"    [{Str(issue, "severity")}] {Str(issue, "message")}");
            }
            return;
        }

        var mode = Str(data, "mode") ?? "new";
        var name = Str(data, "name") ?? "?";
        var id = ShortId(Str(data, "id"));
        var enabled = Bool(data, "enabled") == true ? "enabled" : "disabled";
        var applied = Bool(data, "applied") == true ? "applied" : "pending";
        var pending = Int(data, "pendingChanges") ?? 0;
        w.WriteLine($"{modeTag} Imported ({mode}): {name} [{id}] ({enabled}, {applied}, {pending} pending)");
        if (Bool(data, "needsTrust") == true)
            w.WriteLine("  NOTE: Mod requires trust before enabling (run 'trust <mod>').");
        RenderNotices(data, w);
    }

    private static void RenderModBatch(string modeTag, string command, JsonElement data, TextWriter w)
    {
        var applied = Bool(data, "applied") == true ? "applied" : "not applied";
        var pending = Int(data, "pendingChanges") ?? 0;
        w.WriteLine($"{modeTag} {command}: OK ({applied}, {pending} pending)");
        if (TryGetArray(data, "mods", out var mods))
        {
            foreach (var m in mods.EnumerateArray())
            {
                var st = Bool(m, "enabled") == true ? "ON" : "OFF";
                var sync = Bool(m, "applied") == true ? "APPLIED" : "PENDING";
                w.WriteLine($"  - {ShortId(Str(m, "id"))}  {st,-3}  {sync,-7}  {Str(m, "name")}");
            }
        }
        RenderNotices(data, w);
    }

    private static void RenderOrder(string modeTag, string command, JsonElement data, TextWriter w)
    {
        var applied = Bool(data, "applied") == true ? "applied" : "not applied";
        var pending = Int(data, "pendingChanges") ?? 0;
        if (TryGetObj(data, "mod", out var moved))
            w.WriteLine($"{modeTag} Moved {Str(moved, "name")} [{ShortId(Str(moved, "id"))}] to order #{Int(moved, "order")} ({applied}, {pending} pending).");
        else
            w.WriteLine($"{modeTag} {command}: OK ({applied}, {pending} pending).");

        if (TryGetArray(data, "order", out var order) && order.GetArrayLength() > 0)
        {
            w.WriteLine("  Order (lowest -> highest priority):");
            foreach (var row in order.EnumerateArray())
            {
                var st = Bool(row, "enabled") == true ? "ON " : "OFF";
                w.WriteLine($"    {Int(row, "order"),4}  {st}  {ShortId(Str(row, "id"))}  {Str(row, "name")}");
            }
        }
        RenderNotices(data, w);
    }

    private static void RenderConfig(string modeTag, JsonElement data, TextWriter w)
    {
        var applied = Bool(data, "applied") == true ? "applied" : "not applied";
        var pending = Int(data, "pendingChanges") ?? 0;
        var modName = TryGetObj(data, "mod", out var mod) ? $"{Str(mod, "name")} [{ShortId(Str(mod, "id"))}]" : "?";
        w.WriteLine($"{modeTag} Updated config for {modName} ({applied}, {pending} pending).");
        RenderNotices(data, w);
    }

    private static void RenderRemove(string modeTag, JsonElement data, TextWriter w)
    {
        var applied = Bool(data, "applied") == true ? "applied" : "not applied";
        var pending = Int(data, "pendingChanges") ?? 0;
        var removedName = TryGetObj(data, "removed", out var r) ? $"{Str(r, "name")} [{ShortId(Str(r, "id"))}]" : "?";
        w.WriteLine($"{modeTag} Removed {removedName} ({applied}, {pending} pending).");
        if (TryGetArray(data, "deletedAddedFiles", out var deleted) && deleted.GetArrayLength() > 0)
            w.WriteLine($"  Deleted user-added files: {deleted.GetArrayLength()}");
        RenderNotices(data, w);
    }

    private static void RenderPreview(string modeTag, JsonElement data, TextWriter w)
    {
        var stepCount = TryGetArray(data, "steps", out var steps) ? steps.GetArrayLength() : 0;
        var needsApply = Bool(data, "needsApply") == true;
        w.WriteLine($"{modeTag} Preview: {stepCount} step(s){(needsApply ? " (needs apply)" : " (in sync)")}");
        if (Bool(data, "comparisonFailed") == true)
            w.WriteLine("  WARNING: Comparison failed.");

        if (steps.ValueKind == JsonValueKind.Array && stepCount > 0)
        {
            foreach (var s in steps.EnumerateArray())
            {
                var action = Str(s, "action") ?? "?";
                var target = Str(s, "target") ?? Str(s, "relativePath") ?? "?";
                var modName = Str(s, "modName");
                var modText = string.IsNullOrWhiteSpace(modName) ? string.Empty : $"  ({modName})";
                var backup = Bool(s, "backsUpOriginal") == true ? " [backup]" : string.Empty;
                w.WriteLine($"  {action,-10}  {target}{modText}{backup}");
            }
        }

        if (TryGetArray(data, "drifted", out var drifted) && drifted.GetArrayLength() > 0)
        {
            w.WriteLine($"  Drifted ({drifted.GetArrayLength()}):");
            foreach (var d in drifted.EnumerateArray())
                w.WriteLine($"    [{Str(d, "kind")}] {Str(d, "target")} ({Str(d, "modName")})");
        }

        if (TryGetArray(data, "skipped", out var skipped) && skipped.GetArrayLength() > 0)
        {
            w.WriteLine($"  Skipped ({skipped.GetArrayLength()}):");
            foreach (var s in skipped.EnumerateArray())
                w.WriteLine($"    {Str(s, "target")}: {Str(s, "reason")}");
        }
    }

    private static void RenderApply(string modeTag, JsonElement data, TextWriter w)
    {
        var pending = Int(data, "pendingChanges") ?? 0;
        w.WriteLine($"{modeTag} Apply complete ({pending} pending remaining).");
        if (TryGetArray(data, "keptInGame", out var kept) && kept.GetArrayLength() > 0)
            w.WriteLine($"  WARNING: {kept.GetArrayLength()} mod(s) could not be removed/updated and remain in game.");
        RenderNotices(data, w);
    }

    private static void RenderConflicts(string modeTag, JsonElement data, TextWriter w)
    {
        var worthwhile = Int(data, "worthwhileCount") ?? 0;
        var total = Int(data, "totalCount") ?? worthwhile;
        var comparing = Bool(data, "comparing") == true ? " (still comparing pak contents...)" : string.Empty;
        w.WriteLine($"{modeTag} Conflicts: {worthwhile} active / {total} total{comparing}");

        if (TryGetArray(data, "conflicts", out var conflicts) && conflicts.GetArrayLength() > 0)
        {
            foreach (var c in conflicts.EnumerateArray())
            {
                var kind = Str(c, "kind") ?? "?";
                var itemsCount = Int(c, "itemsCount") ?? 0;
                var names = new List<string>();
                if (TryGetArray(c, "participants", out var parts))
                {
                    foreach (var p in parts.EnumerateArray())
                        names.Add(Str(p, "displayName") ?? "?");
                }
                var note = Bool(c, "patchLost") == true ? " [PATCH-LOST]" : Bool(c, "isSame") == true ? " [SAME]" : string.Empty;
                w.WriteLine($"  [{kind}] ({itemsCount} item(s)){note}: {string.Join(" > ", names)}");
            }
        }
        else
        {
            w.WriteLine("  (no active conflicts)");
        }

        if (TryGetArray(data, "unreadable", out var unreadable) && unreadable.GetArrayLength() > 0)
            w.WriteLine($"  Unreadable paks: {unreadable.GetArrayLength()}");
    }

    private static void RenderHealth(string modeTag, JsonElement data, TextWriter w)
    {
        var at = Str(data, "at");
        w.WriteLine($"{modeTag} Health Check{(string.IsNullOrWhiteSpace(at) ? string.Empty : $" ({at})")}");

        if (TryGetArray(data, "suspects", out var suspects) && suspects.GetArrayLength() > 0)
        {
            w.WriteLine($"  Suspects ({suspects.GetArrayLength()}):");
            foreach (var s in suspects.EnumerateArray())
            {
                w.WriteLine($"    [{Str(s, "confidence")}] {Str(s, "name")}: {Str(s, "problem")}");
                if (Str(s, "advice") is { Length: > 0 } advice)
                    w.WriteLine($"      Advice: {advice}");
            }
        }

        if (TryGetArray(data, "items", out var items) && items.GetArrayLength() > 0)
        {
            w.WriteLine($"  Checks ({items.GetArrayLength()}):");
            foreach (var item in items.EnumerateArray())
                w.WriteLine($"    [{Str(item, "level")}] [{Str(item, "area")}] {Str(item, "message")}");
        }
        else
        {
            w.WriteLine("  (no items)");
        }
    }

    private static void RenderLaunch(string modeTag, JsonElement data, TextWriter w)
    {
        var applied = Bool(data, "applied") == true ? "applied and launched" : "launched without apply";
        w.WriteLine($"{modeTag} Game {applied}.");
        RenderNotices(data, w);
    }

    private static void RenderRestore(string modeTag, JsonElement data, TextWriter w)
    {
        var profile = TryGetObj(data, "activeProfile", out var p) ? Str(p, "name") : null;
        var profileText = string.IsNullOrWhiteSpace(profile) ? string.Empty : $" (active profile: {profile})";
        w.WriteLine($"{modeTag} Restored game to unmodded state{profileText}.");
        RenderNotices(data, w);
    }

    private static void RenderNotices(JsonElement data, TextWriter w)
    {
        var printed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var propName in new[] { "operationNotices", "notices" })
        {
            if (!TryGetArray(data, propName, out var arr)) continue;
            foreach (var item in arr.EnumerateArray())
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text) && printed.Add(text))
                    w.WriteLine($"  Notice: {text}");
            }
        }
    }

    private static void RenderFallbackObject(JsonElement obj, TextWriter w, int indent)
    {
        var pad = new string(' ', indent);
        foreach (var prop in obj.EnumerateObject())
        {
            switch (prop.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteLine($"{pad}{prop.Name}:");
                    RenderFallbackObject(prop.Value, w, indent + 2);
                    break;
                case JsonValueKind.Array:
                    w.WriteLine($"{pad}{prop.Name}: [{prop.Value.GetArrayLength()} item(s)]");
                    break;
                case JsonValueKind.Null:
                    break;
                default:
                    w.WriteLine($"{pad}{prop.Name}: {prop.Value}");
                    break;
            }
        }
    }

    private static void WriteField(TextWriter w, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            w.WriteLine($"  {label,-12}: {value}");
    }

    private static string ShortId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "-";
        return id.Length > 8 ? id[..8] : id;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "~";

    private static bool TryGetObj(JsonElement parent, string name, out JsonElement value)
    {
        if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object)
            return true;
        value = default;
        return false;
    }

    private static bool TryGetArray(JsonElement parent, string name, out JsonElement value)
    {
        if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Array)
            return true;
        value = default;
        return false;
    }

    private static string? Str(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static bool? Bool(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : null;

    private static int? Int(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
            ? n
            : null;
}
