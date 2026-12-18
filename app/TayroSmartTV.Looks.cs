using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tizen.NUI;

// The names and pictures the owner gave tiles in Vetro (dashboard > Launcher), its row order and a few of its settings: TayroSmart
// follows them, so Vetro is the one place to set them. Read from Vetro's API (GET /dock) at start and on every return to Home,
// and kept in a copy of our own (data/vetro-dock.json, only the parts used here) so they hold while Vetro is stopped or still
// starting. Vetro's own state file is internal to it and is no longer read (2026-12-18).
public partial class TayroSmartTV
{
    string VetroCacheFile => System.IO.Path.Combine(Tizen.Applications.Application.Current.DirectoryInfo.Data, "vetro-dock.json");
    Dictionary<string, VetroLook> vetroLooks = new Dictionary<string, VetroLook>();
    List<string> vetroOrder = new List<string>();      // Vetro's row order as this launcher's tile keys
    List<(string id, string label)> vetroTiles = new List<(string id, string label)>();      // Vetro's custom tiles in its row
    List<(int source, string label)> vetroRowInputs = new List<(int source, string label)>();      // inputs pinned to Vetro's row
    VetroSettings vetroSet = new VetroSettings();
    string vetroSubset;                 // what the values above were read from
    bool vetroCacheRead;
    int vetroLooksVersion, vetroLooksDrawn;     // bumped on every change; the version the apps row was last built with
    const string TvStoreId = "A2STVStore.Store";      // the TV-Store app Vetro's "Store in All apps" can point to

    // Vetro's "Reduce motion": Home's focus, scroll and page moves jump instead of gliding. Fades, the splash and
    // anything that loops keep their own timing.
    static bool NoMotion;
    sealed class Motion : Animation
    {
        public Motion(int ms) : base(NoMotion ? 1 : ms) { }
    }

    // The store the All apps tile opens: TV-Store when Vetro says so and it is installed, Samsung's otherwise.
    string StoreAppId() => vetroSet.AppStore == "tvstore" && InstalledQuick(TvStoreId) ? TvStoreId : "com.samsung.tv.store";

    // The values in effect. The first call reads our copy, unless Vetro has already answered.
    Dictionary<string, VetroLook> Looks()
    {
        if (!vetroCacheRead)
        {
            vetroCacheRead = true;
            try { if (File.Exists(VetroCacheFile)) ApplyVetroDock(File.ReadAllText(VetroCacheFile), "copy"); }
            catch (Exception ex) { Log("vetro-copy-error", new { ex.Message }); }
        }
        return vetroLooks;
    }

    // An answer of GET /dock, or our copy of one: read when it differs from the last one. True when something changed.
    bool ApplyVetroDock(string json, string from)
    {
        vetroCacheRead = true;          // a fresh answer wins over an older copy read later
        string subset = VetroParse.DockSubset(json);
        if (subset == null || subset == vetroSubset) return false;
        vetroSubset = subset;
        vetroLooks = VetroParse.Looks(subset);
        vetroOrder = VetroParse.RowOrder(subset, TvTileId);
        vetroTiles = VetroParse.Tiles(subset);
        vetroRowInputs = VetroParse.RowInputs(subset);
        vetroSet = VetroParse.Settings(subset);
        NoMotion = vetroSet.NoMotion;
        // The clock follows Vetro when Vetro's choice changes; changing it here holds until then.
        if (vetroSet.Clock != null && vetroSet.Clock != prefs.VetroClockSeen)
        {
            prefs.VetroClockSeen = vetroSet.Clock; prefs.Clock12 = vetroSet.Clock == "12"; SavePrefs();
        }
        vetroLooksVersion++;
        if (from == "api")
            try { File.WriteAllText(VetroCacheFile, subset); } catch (Exception ex) { Log("vetro-copy-write-error", new { ex.Message }); }
        Log("vetro-looks", new { from, n = vetroLooks.Count, order = vetroOrder.Count, cards = vetroSet.Cards.Count, tiles = vetroTiles.Count, inputs = vetroRowInputs.Count });
        return true;
    }

    // When the owner changed a name, a picture or the order in Vetro: draw the row and the apps page again.
    void ApplyLooksIfChanged()
    {
        Looks();
        if (vetroLooksVersion == vetroLooksDrawn || rows.Count == 0 || moving) return;
        bool inRow = focused != null && rowIndex == 0 && rows[0].Items.Contains(focused);
        RebuildAppsRow();
        if (inRow) { itemIndex = Math.Min(itemIndex, rows[0].Items.Count - 1); FocusItem(); }
        appsSignature = null; RefreshAppsIfChanged();
    }

    // One of Vetro's custom tiles in the row: its id here is its row key, "tile:<id>".
    static bool IsVetroTile(string id) => id != null && id.StartsWith("tile:", StringComparison.Ordinal);
    // An input pinned to Vetro's row: its id here is its row key, "source:<n>".
    static bool IsVetroInput(string id) => id != null && id.StartsWith("source:", StringComparison.Ordinal);
    // A tile that comes from Vetro's row rather than an installed app: it is taken out of the row in Vetro, not here.
    static bool FromVetroRow(string id) => IsVetroTile(id) || IsVetroInput(id);
    // The row key Vetro keeps an app's (or a custom tile's, or an input's) name and picture under.
    static string LookKey(string appId) => FromVetroRow(appId) ? appId : "app:" + appId;

    // The owner's name for an app, or null.
    string LookName(string appId) => appId != null && Looks().TryGetValue(LookKey(appId), out var l) && !string.IsNullOrEmpty(l.Name) ? l.Name : null;

    // The owner's picture for a row key ("app:<id>", "source:<n>", "live:..."), or null. Only a file that is there.
    string LookPicture(string key) => key != null && Looks().TryGetValue(key, out var l) && l.Picture != null && File.Exists(l.Picture) ? l.Picture : null;
    // True when that picture is a library glyph (see VetroLook.Glyph).
    bool LookGlyph(string key) => key != null && Looks().TryGetValue(key, out var l) && l.Glyph;
    string LookIcon(string appId) => appId == null ? null : LookPicture(LookKey(appId));
    string LookLivePicture() => Looks().Keys.Where(k => k.StartsWith("live:", StringComparison.Ordinal)).Select(LookPicture).FirstOrDefault(p => p != null);
}
