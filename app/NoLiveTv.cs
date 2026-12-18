// Builds without the local live TV module (app/private, never published). Live TV then has no entry point: the TV tab and
// the TV tile are left out, so the TV page and full-screen code that still compiles is never reached. This file only gives
// that code the shapes it names; with the module present (TVS_LOCAL) it is empty.
#if !TVS_LOCAL
using System;

namespace TayroPrivate
{
    public static class TvsLocal
    {
        // A channel as the TV module reads it; plain data.
        public sealed class Channel { public ulong Id; public int Major, Minor; public string Name; public bool Radio; public string Program; public DateTime? Start, End; }
    }
}

// Live TV state and steps that shared code reads or calls: never on, never shown.
public sealed partial class TayroSmartTV
{
    bool tvFull, fullAfterLive;
    bool FullBannerShown() => false;
    void RefreshTvTile() { }
    void ShowTvShelf() { }
    void OpenTvFromTile() { }
}
#endif
