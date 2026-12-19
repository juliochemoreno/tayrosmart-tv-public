using System;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;

// Night dimming (Settings > Appearance > Dim at night; the rules are NightDim in Logic.cs): a black veil over the launcher's own
// screens. It lives in a layer of its own above the default one, because menus, the guide and the screen saver are raised to the
// top of the default layer each time they open and would otherwise come out over it. It takes no keys. Other apps have their
// own windows, so they are never under it; the bar shown over an app (its own window) is left alone too.
public partial class TayroSmartTV
{
    Layer nightLayer;
    View nightVeil;
    Animation nightFade;
    bool nightShown;

    // Called when anything it depends on changes: the clock (every 30 s), full screen, the screen saver, its two settings.
    void UpdateNightDim()
    {
        try
        {
            bool show = NightDim.Shows(prefs.NightDim, DateTime.Now.Hour, tvFull, saverOn);
            float target = show ? NightDim.Opacity(prefs.NightDimLevel) : 0f;
            if (nightVeil == null)
            {
                if (!show) return;
                nightLayer = new Layer();
                Window.Default.AddLayer(nightLayer);
                nightVeil = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = new Color(0, 0, 0, 1), Opacity = 0f };
                nightLayer.Add(nightVeil);
            }
            if (show == nightShown && Math.Abs(nightVeil.Opacity - target) < 0.01f) return;
            if (show != nightShown) Log("night-dim", new { on = show, schedule = NightDim.Schedule(prefs.NightDim), level = NightDim.Level(prefs.NightDimLevel) });
            nightShown = show;
            nightLayer.RaiseToTop();
            nightFade?.Stop();
            nightFade = new Animation(600) { DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseInOutSine) };
            nightFade.AnimateTo(nightVeil, "Opacity", target);
            nightFade.Play();
        }
        catch (Exception ex) { Log("night-dim-error", new { ex.Message }); }
    }
}
