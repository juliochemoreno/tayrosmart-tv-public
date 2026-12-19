// Lightweight static localization (i18n) for TayroSmart TV.
// Detects the TV's system language at startup via Tizen vconf with a .NET CultureInfo fallback.
// Spanish ("es*") renders Spanish UI strings; any other language defaults to English.

using System;
using System.Globalization;
using System.Runtime.InteropServices;

public static class L
{
    [DllImport("libvconf.so.0")]
    static extern IntPtr vconf_get_str(string key);

    [DllImport("libc.so.6")]
    static extern void free(IntPtr ptr);

    public static bool IsSpanish { get; private set; } = true;
    public static string DetectedCode { get; private set; } = "es";
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("es-CO");

    static string ReadVconfString(string key)
    {
        try
        {
            IntPtr p = vconf_get_str(key);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringAnsi(p); }
            finally { free(p); }
        }
        catch { return null; }
    }

    public static void Init()
    {
        // The TV's menu language (e.g. "es_MX.utf8"). On a cold boot the process culture is still invariant ("iv"), so the
        // culture is only a fallback; reading the wrong keys here made the app start in English after every boot.
        string raw = ReadVconfString("db/menu_widget/language");
        if (string.IsNullOrWhiteSpace(raw))
        {
            try { raw = CultureInfo.CurrentUICulture?.Name; } catch { }
        }
        if (string.IsNullOrWhiteSpace(raw))
        {
            try { raw = CultureInfo.CurrentUICulture?.TwoLetterISOLanguageName; } catch { }
        }
        if (raw != null && raw.Trim().Equals("iv", StringComparison.OrdinalIgnoreCase)) raw = null;
        DetectedCode = string.IsNullOrWhiteSpace(raw) ? "es" : raw.Trim();
        IsSpanish = DetectedCode.StartsWith("es", StringComparison.OrdinalIgnoreCase);
        Culture = CultureInfo.GetCultureInfo(IsSpanish ? "es-CO" : "en-US");
    }

    // ---------- Header & Navigation Rail
    public static string TabDiscover => IsSpanish ? "Descubrir" : "Discover";
    public static string TabHome => IsSpanish ? "Inicio" : "Home";
    public static string TabApps => "Apps";
    public static string TabTv => "TV";
    public static string RailInputs => IsSpanish ? "Entradas" : "Inputs";
    public static string RailSmartHub => "Smart Hub";
    public static string RailSettings => IsSpanish ? "Ajustes" : "Settings";

    // ---------- Home & Apps Row
    public static string AllAppsTitle => IsSpanish ? "Todas las apps" : "All Apps";
    public static string AppsCountSuffix => " apps";
    public static string DownloadedAppsRow => IsSpanish ? "Apps descargadas" : "Downloaded Apps";
    public static string ContinueWatching => IsSpanish ? "Seguir viendo" : "Continue Watching";
    public static string FeaturedOnPrefix => IsSpanish ? "Destacado en " : "Featured on ";
    public static string TelevisionInput => IsSpanish ? "Televisión" : "Live TV";
    public static string AntennaSub => IsSpanish ? "Antena" : "Antenna";
    public static string Hdmi1Sub => IsSpanish ? "Entrada HDMI 1" : "HDMI 1 Input";
    public static string ContinueTvLabel => IsSpanish ? "la TV" : "TV";
    public static string WhereYouLeftOff => IsSpanish ? "Donde lo dejaste" : "Where you left off";
    public static string MoveTileHint => IsSpanish ? "← → mover · OK listo · se quita en Vetro" : "← → move · OK done · removed in Vetro";
    public static string MoveAppHint => IsSpanish ? "← → mover · ↓ quitar · OK listo" : "← → move · ↓ remove · OK done";
    public static string HomeBarTitle => IsSpanish ? "Home sobre una app" : "Home over an app";
    public static string HomeBarOn => IsSpanish ? "Barra" : "Bar";
    public static string HomeBarOff => IsSpanish ? "Inicio completo" : "Full Home";
    public static string HomeBarHint => IsSpanish ? "Barra: Home muestra tus apps abajo y la app sigue detrás; Home otra vez abre el inicio. Con un Vetro que lo permite, el vídeo sigue sonando; si no, se pausa mientras está la barra." : "Bar: Home shows your apps at the bottom with the app still behind; Home again opens Home. With a Vetro that allows it the video keeps playing; otherwise it pauses while the bar is up.";
    public static string AppsBarTitle => IsSpanish ? "Fila de apps" : "Apps row";
    public static string AppsBarOn => IsSpanish ? "Barra de iconos" : "Icon bar";
    public static string AppsBarOff => IsSpanish ? "Tarjetas" : "Cards";
    public static string AppsBarHint => IsSpanish ? "Tarjetas anchas, o iconos cuadrados sobre una barra de cristal" : "Wide cards, or square icons on a glass bar";
    public static string ControlTile => "Control";
    public static string ControlTitle => IsSpanish ? "Centro de control" : "Control center";
    public static string RunningHintShort => IsSpanish ? "OK: ir    Mantén OK: cerrar    ◀ ▶: tarjetas" : "OK: go    Hold OK: close    ◀ ▶: cards";
    public static string CardHint => IsSpanish ? "OK: elegir    ◀ ▶: tarjetas    Atrás: salir" : "OK: choose    ◀ ▶: cards    Back: leave";
    public static string CardSleep => IsSpanish ? "Apagado" : "Sleep";
    public static string CardAudio => "Audio";
    public static string AudioTvSpeakers => IsSpanish ? "Altavoces de la TV" : "TV speakers";
    public static string AudioConnected => IsSpanish ? "Conectado" : "Connected";
    public static string AudioNoBluetooth => IsSpanish ? "Bluetooth no disponible" : "Bluetooth is not available";
    public static string CardPicture => IsSpanish ? "Imagen" : "Picture";
    public static string CardFailed => IsSpanish ? "No se pudo cambiar" : "It did not work";
    // Vetro's own cards speak English: the lines it is known to say, in the user's language (a Shard's own text is left as it is).
    public static string CardNote(string note)
    {
        if (string.IsNullOrEmpty(note)) return null;
        if (!IsSpanish) return note;
        switch (note)
        {
            case "Not available": return "No disponible";
            case "It did not work": return "No se pudo cambiar";
            case "Set in Samsung's menu": return "Se cambia en el menú de Samsung";
            case "Unknown card": return "Vetro no conoce esta tarjeta";
            default: return note;
        }
    }
    public static string PictureMode(string name)
    {
        if (!IsSpanish) return name;
        switch (name)
        {
            case "Dynamic": return "Dinámico";
            case "Standard": return "Estándar";
            case "Movie": return "Película";
            case "Entertain": return "Entretenimiento";
            case "Calibrated Night": return "Calibrado noche";
            case "Calibrated Day": return "Calibrado día";
            case "Adaptive Picture": return "Imagen adaptativa";
            case "Game": return "Juego";
            case "See colours": return "Ver colores";
            default: return name;      // Eco, Natural, Filmmaker Mode
        }
    }
    public static string CardLoading => IsSpanish ? "Cargando…" : "Loading…";
    public static string CardEmpty => IsSpanish ? "Esta tarjeta no tiene acciones" : "This card has no actions";
    public static string CardWorking => IsSpanish ? "Un momento…" : "One moment…";
    public static string CardUnavailable => IsSpanish ? "Vetro no responde" : "Vetro does not answer";
    public static string RunningTile => IsSpanish ? "En marcha" : "Running";
    public static string RunningTitle => IsSpanish ? "Apps en marcha" : "Running apps";
    public static string RunningNone => IsSpanish ? "No hay apps abiertas" : "No apps are open";
    public static string RunningHint => IsSpanish ? "OK: ir a la app    Mantén OK: cerrarla    Atrás: salir" : "OK: go to the app    Hold OK: close it    Back: leave";
    public static string RunningCount(int n) => IsSpanish ? (n == 1 ? "1 abierta" : n + " abiertas") : n + " open";
    public static string AppsRowHint => IsSpanish ? "Mantén OK sobre una app para añadirla a la fila de inicio o quitarla" : "Hold OK on an app to add it to the Home row or take it out";
    public static string MoveRowHint => IsSpanish ? "↑ ↓ para mover la fila · OK para terminar" : "↑ ↓ to move row · OK when done";

    // ---------- Live TV Page
    public static string LiveTvTitle => IsSpanish ? "Televisión en vivo" : "Live TV";
    public static string ReadingChannels => IsSpanish ? "Leyendo canales…" : "Reading channels…";
    public static string NoAntennaChannels => IsSpanish ? "No hay canales de antena guardados" : "No saved antenna channels";
    public static string AntennaChannelSummary(int tvCount, int radioCount) =>
        IsSpanish
            ? "Antena · " + tvCount + " de TV" + (radioCount > 0 ? " · " + radioCount + " de radio" : "")
            : "Antenna · " + tvCount + " TV" + (radioCount > 0 ? " · " + radioCount + " radio" : "");
    public static string OnAirBadge => IsSpanish ? "En el aire" : "On Air";
    public static string RadioBadge => "Radio";
    public static string ChannelPrefix => IsSpanish ? "Canal " : "Channel ";
    public static string RadioAudioOnly => IsSpanish ? "Emisora de radio · solo audio" : "Radio station · audio only";
    public static string NoProgramInfo => IsSpanish ? "Sin información de guía disponible" : "No program guide information";
    public static string OkToPreview => IsSpanish ? "OK · Ver aquí" : "OK · Preview";
    public static string RightFullscreen => IsSpanish ? "→ Pantalla completa" : "→ Full screen";
    public static string OkFullscreen => IsSpanish ? "OK · Pantalla completa" : "OK · Full screen";
    public static string OkToWatch(bool isRadio) =>
        IsSpanish
            ? "OK · " + (isRadio ? "Escuchar" : "Pantalla completa")
            : "OK · " + (isRadio ? "Listen" : "Full screen");
    public static string RemainingMinutes(int min) =>
        IsSpanish ? "Quedan " + min + " min" : min + " min left";
    public static string DigitalBroadcastHint(bool isRadio) =>
        IsSpanish
            ? (isRadio ? "Señal digital de audio · Pulsa OK para escuchar en pantalla completa" : "Señal digital en directo · Pulsa OK para ver en pantalla completa")
            : (isRadio ? "Digital audio broadcast · Press OK to listen in full screen" : "Live digital broadcast · Press OK to watch in full screen");

    // ---------- Wallpapers & Patterns
    public static string WallCoast => IsSpanish ? "Pueblo costero" : "Coastal Village";
    public static string WallValleySnow => IsSpanish ? "Valle nevado" : "Snowy Valley";
    public static string WallForest => IsSpanish ? "Sendero en el bosque" : "Forest Trail";
    public static string WallAurora => "Aurora";
    public static string WallNightSky => IsSpanish ? "Cielo nocturno" : "Night Sky";
    public static string WallEarth => IsSpanish ? "La Tierra de noche" : "Earth at Night";
    public static string WallMilkyWay => IsSpanish ? "Vía Láctea" : "Milky Way";
    public static string WallKyoto => IsSpanish ? "Kioto" : "Kyoto";
    public static string WallHills => IsSpanish ? "Colinas doradas" : "Golden Hills";
    public static string WallWaterfall => IsSpanish ? "Cascada" : "Waterfall";

    public static string PatternCircuit => IsSpanish ? "Circuito" : "Circuit";
    public static string PatternGrid => IsSpanish ? "Cuadrícula" : "Grid";
    public static string PatternDots => IsSpanish ? "Puntos" : "Dots";

    public static string SolidColor => IsSpanish ? "Color sólido" : "Solid color";
    public static string Rotate15MinStatus => IsSpanish ? "Cambia cada 15 minutos" : "Changes every 15 minutes";
    public static string Rotate15MinOption => IsSpanish ? "Cambiar cada 15 minutos" : "Change every 15 minutes";
    public static string SolidColorHint => IsSpanish ? "Solo el color de TayroSmart TV." : "Only the TayroSmart TV brand color.";
    public static string Rotate15MinHint => IsSpanish ? "Una foto distinta de la colección cada 15 minutos." : "A different photo from the collection every 15 minutes.";
    public static string PatternHint => IsSpanish ? "Un patrón sutil con los colores de TayroSmart TV." : "A subtle pattern with TayroSmart TV colors.";
    public static string PhotoCreditHint(string credit) =>
        IsSpanish
            ? "Foto de " + credit + " en Unsplash. Detrás del panel ves cómo queda."
            : "Photo by " + credit + " on Unsplash. Previewed behind this panel.";

    // ---------- Settings Panel
    public static string HomeTitle => IsSpanish ? "Inicio" : "Home";
    public static string FullHint => IsSpanish ? "↑: guía    OK: canales    ◀: audio    ▶: número    Atrás: ocultar" : "↑: guide    OK: channels    ◀: audio    ▶: number    Back: hide";
    public static string GuideNoInfo => IsSpanish ? "Sin información" : "No information";
    public static string GuideHint => IsSpanish ? "OK: ver canal    ◀ ▶: programa    ▲ ▼: canal    CH: página    Atrás: cerrar" : "OK: watch    ◀ ▶: programme    ▲ ▼: channel    CH: page    Back: close";
    public static string FullBrowseHint => IsSpanish ? "OK para ver este canal   Atrás para volver" : "OK to watch this channel   Back to return";
    public static string FullListHint => IsSpanish ? "OK: ver    ◀ ▶: página    Play: favorito    ↑: filtros" : "OK: watch    ◀ ▶: page    Play: favorite    ↑: filters";
    public static string NoGuideInfo => IsSpanish ? "Sin información del programa" : "No program info";
    public static string ChannelNotFound => IsSpanish ? "No hay canal {0}" : "No channel {0}";
    public static string TvOpenTitle => IsSpanish ? "Al abrir TV" : "When opening TV";
    public static string TvOpenList => IsSpanish ? "Lista con vista previa" : "List with preview";
    public static string TvOpenFull => IsSpanish ? "Pantalla completa" : "Full screen";
    public static string TvOpenHint => IsSpanish ? "OK cambia entre ver la lista de canales o ir directo al último canal en pantalla completa." : "OK switches between the channel list and going straight to the last channel full screen.";
    public static string HoldOkFavorite => IsSpanish ? "Mantén OK: ☆ favorito" : "Hold OK: ☆ favorite";
    public static string HoldOkUnfavorite => IsSpanish ? "Mantén OK: quitar ★" : "Hold OK: remove ★";
    public static string RightFavorite => "Play  ☆";
    public static string RightUnfavorite => "Play  ★";
    public static string Favorites => IsSpanish ? "Favoritos" : "Favorites";
    public static string AllChannels => IsSpanish ? "Canales" : "Channels";
    public static string FilterAll => IsSpanish ? "Todos" : "All";
    public static string FilterTv => IsSpanish ? "TV" : "TV";
    public static string FilterRadio => IsSpanish ? "Radio" : "Radio";
    public static string NoChannelsInFilter => IsSpanish ? "No hay canales con este filtro" : "No channels match this filter";
    public static string PadTitle => IsSpanish ? "Ir al canal" : "Go to channel";
    public static string PadDelete => IsSpanish ? "Borrar" : "Delete";
    public static string PadGo => IsSpanish ? "Ir" : "Go";
    public static string NextUp(string time, string title) => (IsSpanish ? "Luego  " : "Next  ") + time + "  " + title;
    public static string PadHint => IsSpanish ? "Escribe el número" : "Type the number";
    public static string ChannelsTitle => IsSpanish ? "Canales" : "Channels";
    public static string HomeTvVideoTitle => IsSpanish ? "Vista previa del canal" : "Channel preview";
    public static string HomeTvVideoHint => IsSpanish ? "Con el foco en la tarjeta de TV, la portada muestra el canal en vivo sin sonido. Puede tardar un segundo en aparecer." : "With the TV tile focused, the shelf plays the live channel without sound. It can take a second to appear.";
    public static string Watch => IsSpanish ? "Ver" : "Watch";
    public static string On => IsSpanish ? "Activado" : "On";
    public static string Off => IsSpanish ? "Desactivado" : "Off";
    public static string Trending => IsSpanish ? "En tendencia" : "Trending";
    public static string TrendingMusic => IsSpanish ? "Lo más escuchado" : "Top albums";
    public static string LiveShelfTitle => IsSpanish ? "Sugerencias al enfocar una app" : "Suggestions on app focus";
    public static string ShelfSection => IsSpanish ? "Qué muestra la portada" : "What the shelf shows";
    public static string LiveShelfHint => IsSpanish ? "Al enfocar una app de streaming o música, la portada muestra títulos y álbumes populares de esa app (necesita internet)." : "When a streaming or music app is focused, the shelf shows popular titles and albums from it (needs internet).";
    public static string IdleAppsTitle => IsSpanish ? "Cerrar apps inactivas" : "Close idle apps";
    public static string IdleAppsHint => IsSpanish ? "Cierra solas las apps que llevan este tiempo en segundo plano. Si el modo rendimiento de Vetro está activo, lo hace Vetro, que no cierra las que están sonando." : "Automatically closes apps left in the background for this long. While Vetro's performance mode is on, Vetro does it instead and leaves apps playing sound alone.";
    public static string QuickTitle => IsSpanish ? "Ajustes Rápidos" : "Quick Settings";
    public static string QuickHint => IsSpanish ? "Volumen, brillo, temporizador, salida de audio Bluetooth y ajustes esenciales." : "Volume, brightness, sleep timer, Bluetooth audio and essential controls.";
    public static string Muted => IsSpanish ? "Silenciado" : "Muted";
    public static string VolumePrefix => IsSpanish ? "Vol." : "Vol.";
    public static string VolumeTitle => IsSpanish ? "Volumen" : "Volume";
    public static string MuteTitle => IsSpanish ? "Silencio" : "Mute";
    public static string BrightnessTitle => IsSpanish ? "Brillo" : "Brightness";
    public static string GameModeTitle => IsSpanish ? "Modo juego" : "Game mode";
    public static string GameModeHint => IsSpanish ? "OK para activar o desactivar la baja latencia para consolas y PC." : "OK to toggle low latency for gaming and PC.";
    public static string TvSleepTitle => IsSpanish ? "Temporizador de apagado" : "Sleep timer";

    // ---------- Connectivity & System
    public static string ConnectivityTitle => IsSpanish ? "Conectividad y Red" : "Connectivity & Network";
    public static string ConnectivityHint => IsSpanish ? "Red, Wi-Fi y Bluetooth." : "Network, Wi-Fi and Bluetooth.";
    public static string NetworkTitle => IsSpanish ? "Red" : "Network";
    public static string NetworkHint => IsSpanish ? "Abre la configuración de red y Wi-Fi de Samsung." : "Opens Samsung's network and Wi-Fi settings.";
    public static string BluetoothDevicesTitle => IsSpanish ? "Bluetooth" : "Bluetooth";
    public static string BluetoothDevicesHint => IsSpanish ? "Controles remotos, teclados, mandos y accesorios Bluetooth." : "Remotes, keyboards, gamepads, and Bluetooth accessories.";
    public static string BluetoothAudioTitle => IsSpanish ? "Salida del sonido" : "Sound output";
    public static string BluetoothAudioHint => IsSpanish ? "Altavoz del TV, barra de sonido o auriculares y parlantes Bluetooth. Abre los ajustes de Samsung." : "TV speaker, soundbar, or Bluetooth headphones and speakers. Opens Samsung settings.";
    public static string SystemSettingsTitle => IsSpanish ? "Todos los ajustes del TV" : "All TV settings";
    public static string SystemSettingsHint => IsSpanish ? "El menú completo de ajustes de Samsung: imagen, sonido, red y general." : "Complete native Samsung menu (picture, sound, general).";
    public static string SamsungHomeTitle => IsSpanish ? "Inicio de Samsung" : "Samsung Home";
    public static string SamsungHomeHint => IsSpanish ? "Abre el inicio original de Samsung. El botón Home te devuelve a TayroSmart TV." : "Opens Samsung's own home screen. The Home button brings you back to TayroSmart TV.";
    public static string SleepIn => IsSpanish ? "se detiene en {0} min" : "stops in {0} min";
    public static string SaverTitle => IsSpanish ? "Protector de pantalla" : "Screen saver";
    public static string SaverHint => IsSpanish ? "En el inicio, tras un rato sin tocar nada, muestra la hora sobre tu fondo, vídeos o arte. Cualquier tecla lo cierra." : "On Home, after a while with no key pressed, shows the clock over your wallpaper, videos or art. Any key closes it.";
    public static string SaverAfter => IsSpanish ? "Empieza tras" : "Starts after";
    public static string SaverAfterHint => IsSpanish ? "Tiempo sin tocar nada antes de que aparezca. Con 15 o 30 segundos puedes probarlo sin esperar." : "Idle time before it appears. 15 or 30 seconds let you try it without waiting.";
    public static string SaverShowSection => IsSpanish ? "Qué muestra" : "What it shows";
    public static string SaverWallpaper => IsSpanish ? "Tu fondo de pantalla" : "Your wallpaper";
    public static string SaverWallpaperHint => IsSpanish ? "El fondo elegido en Apariencia, con un movimiento lento." : "The wallpaper chosen in Appearance, drifting slowly.";
    public static string SaverAerials => IsSpanish ? "Vídeos aéreos de Apple" : "Apple aerial videos";
    public static string SaverAerialsHint => IsSpanish ? "Vídeos desde los servidores de Apple. Si no cargan, se queda tu fondo." : "Clips streamed from Apple's servers. If they do not load, your wallpaper stays.";
    public static string SaverArt => IsSpanish ? "Galería de arte" : "Art gallery";
    public static string SaverArtHint => IsSpanish ? "La TV como un cuadro: obras de dominio público del Met, el Art Institute de Chicago y el Museo de Arte de Cleveland, enmarcadas y sin reloj. Cambia cada 5 minutos." : "The TV as a framed picture: public-domain works from The Met, the Art Institute of Chicago and the Cleveland Museum of Art, framed, with no clock. A new one every 5 minutes.";
    public static string SaverFrame => IsSpanish ? "Marco" : "Frame";
    public static string NightDimTitle => IsSpanish ? "Atenuar de noche" : "Dim at night";
    public static string NightDimHint => IsSpanish ? "Oscurece el inicio, los menús, la guía y el salvapantallas en ese horario. La TV en directo a pantalla completa y las apps no cambian." : "Darkens Home, the menus, the guide and the screen saver during those hours. Live TV in full screen and apps do not change.";
    public static string NightDimSchedule(string s) => s == "22-7" ? "22:00 – 7:00" : s == "20-6" ? "20:00 – 6:00" : s == "always" ? (IsSpanish ? "Siempre" : "Always") : Off;
    public static string NightDimLevelTitle => IsSpanish ? "Nivel de atenuación" : "Dimming level";
    public static string NightDimLevelHint => IsSpanish ? "Cuánto se oscurece la pantalla cuando Atenuar de noche está activo." : "How much darker the screen gets while Dim at night is on.";
    public static string NightDimLevel(string l) => l == "low" ? (IsSpanish ? "Bajo" : "Low") : l == "high" ? (IsSpanish ? "Alto" : "High") : (IsSpanish ? "Medio" : "Medium");
    public static string SaverPlaque => IsSpanish ? "Placa del museo" : "Museum label";
    public static string SaverPlaqueHint => IsSpanish ? "Una placa bajo el cuadro con el título, el autor, la fecha y el museo. Solo con el marco «Pared de galería»." : "A label under the work with its title, artist, date and museum. Only with the “Gallery wall” frame.";
    public static string SaverArtEvery => IsSpanish ? "Cambiar cada" : "Change every";
    public static string SaverArtEveryHint => IsSpanish ? "Cuánto tiempo se queda cada obra antes de pasar a la siguiente." : "How long each work stays before the next one.";
    public static string SaverFrameHint => IsSpanish ? "Cómo se presenta cada obra: en un marco sobre una pared de galería, con paspartú claro u oscuro, o sin marco a toda pantalla (recortada)." : "How each work is shown: in a frame on a gallery wall, with a light or dark mat, or with no frame filling the screen (cropped).";
    public static string FrameName(string f) => f == "mat" ? (IsSpanish ? "Paspartú claro" : "Light mat") : f == "darkmat" ? (IsSpanish ? "Paspartú oscuro" : "Dark mat") : f == "none" ? (IsSpanish ? "Sin marco" : "No frame") : (IsSpanish ? "Pared de galería" : "Gallery wall");
    public static string SaverWallpaperShort => IsSpanish ? "Fondo" : "Wallpaper";
    public static string SaverAerialsShort => IsSpanish ? "Vídeos" : "Videos";
    public static string SaverArtShort => IsSpanish ? "Arte" : "Art";
    public static string RecentRow => IsSpanish ? "Reciente" : "Recent";
    public static string SectionSystem => IsSpanish ? "Sistema" : "System";
    public static string PictureTitle => IsSpanish ? "Imagen" : "Picture";
    public static string PictureHint => IsSpanish ? "Modo juego y los ajustes de imagen de Samsung." : "Game mode and Samsung's picture settings.";
    public static string PictureMoreTitle => IsSpanish ? "Más ajustes de imagen" : "More picture settings";
    public static string PictureMoreHint => IsSpanish ? "Modo de imagen, tamaño y ajustes expertos. Abre los ajustes de Samsung." : "Picture mode, size and expert settings. Opens Samsung settings.";
    public static string SoundTitle => IsSpanish ? "Sonido" : "Sound";
    public static string SoundHint => IsSpanish ? "Salida del sonido y los ajustes de sonido de Samsung." : "Sound output and Samsung's sound settings.";
    public static string SoundMoreTitle => IsSpanish ? "Más ajustes de sonido" : "More sound settings";
    public static string SoundMoreHint => IsSpanish ? "Modo de sonido y ajustes expertos. Abre los ajustes de Samsung." : "Sound mode and expert settings. Opens Samsung settings.";
    public static string ConnectionsTitle => IsSpanish ? "Conexiones" : "Connections";
    public static string ConnectionsMoreTitle => IsSpanish ? "Más conexiones" : "More connections";
    public static string ConnectionsMoreHint => IsSpanish ? "AirPlay, Google Cast, Multi Control y dispositivos. Abre los ajustes de Samsung." : "AirPlay, Google Cast, Multi Control and devices. Opens Samsung settings.";
    public static string HomeGroupHint => IsSpanish ? "Portada o Sencillo, qué muestra la portada, la fila de apps, Home sobre una app y cómo se abre la TV." : "Featured or Simple, what the shelf shows, the apps row, Home over an app and how TV opens.";
    public static string AppearanceTitle => IsSpanish ? "Apariencia" : "Appearance";
    public static string AppearanceHint => IsSpanish ? "Tema, fondo, reloj, protector de pantalla y clima." : "Theme, wallpaper, clock, screen saver and weather.";
    public static string SystemGroupHint => IsSpanish ? "Imagen, sonido y conexiones del TV, Vetro, ajustes e inicio de Samsung y acerca de." : "The TV's picture, sound and connections, Vetro, Samsung's settings and about.";
    public static string AppsGroup => "Apps";
    public static string AppsGroupHint => IsSpanish ? "Gestionar o eliminar apps, cerrar las que quedan abiertas y el orden de la fila." : "Manage or delete apps, close the ones left open, and the row order.";
    public static string HomeMode => IsSpanish ? "Modo" : "Mode";
    public static string LayoutSimple => IsSpanish ? "Sencillo" : "Simple";
    public static string LayoutBillboard => IsSpanish ? "Portada" : "Featured";
    public static string Wallpaper => IsSpanish ? "Fondo de pantalla" : "Wallpaper";
    public static string SeeAllApps => IsSpanish ? "Ver todas" : "See all";
    public static string AppBadge => IsSpanish ? "App" : "App";
    public static string Open => IsSpanish ? "Abrir" : "Open";
    public static string OpenIn(string app) => IsSpanish ? "Abrir en " + app : "Open in " + app;
    public static string CloseBackgroundApps => IsSpanish ? "Cerrar apps en segundo plano" : "Close background apps";
    public static string CloseBackgroundAppsHint => IsSpanish ? "Cierra las apps que quedaron abiertas detrás para liberar memoria. TayroSmart TV y los servicios del TV no se cierran." : "Closes apps left open in the background to free memory. TayroSmart TV and TV services stay open.";
    public static string ClosingApps => IsSpanish ? "Cerrando…" : "Closing…";
    public static string CloseAppsNotAllowed => IsSpanish ? "El TV no lo permitió" : "Not allowed by the TV";
    public static string ClosedApps(int n) => IsSpanish ? (n == 0 ? "No había apps abiertas" : n == 1 ? "1 app cerrada" : n + " apps cerradas") : (n == 0 ? "No apps were open" : n + " closed");
    public static string ManageApps => IsSpanish ? "Gestionar o eliminar apps" : "Manage / Delete apps";
    public static string ManageAppsHint => IsSpanish ? "Abre la administración de apps de Samsung para desinstalar aplicaciones." : "Opens Samsung's app management to uninstall apps.";
    public static string Appearance => IsSpanish ? "Apariencia" : "Appearance";
    public static string Advanced => IsSpanish ? "Avanzado" : "Advanced";
    public static string AdvancedHint => IsSpanish ? "Cerrar apps en segundo plano y versión de TayroSmart TV." : "Close background apps and the TayroSmart TV version.";
    public static string WeatherSettingsHint => IsSpanish ? "Ciudad del clima y unidad de temperatura." : "Weather city and temperature unit.";
    public static string ThemeTitle => IsSpanish ? "Tema" : "Theme";
    public static string ThemeHint => IsSpanish ? "Los colores de toda la interfaz." : "The colors of the whole interface.";
    public static string ThemePurple => IsSpanish ? "Morado" : "Purple";
    public static string ThemePurpleHint => IsSpanish ? "Los colores morados de TayroSmart TV." : "TayroSmart TV purple colors.";
    public static string ThemeGraphite => IsSpanish ? "Grafito" : "Graphite";
    public static string ThemeGraphiteHint => IsSpanish ? "Grafito y grises neutros." : "Neutral graphite and grays.";
    public static string WallpaperSettingHint => IsSpanish ? "Fotos detrás del inicio, con un velo para que todo se lea bien." : "Background photos on Home with a readability scrim.";
    public static string Clock => IsSpanish ? "Reloj" : "Clock";
    public static string Clock12h => IsSpanish ? "12 horas" : "12-hour";
    public static string Clock24h => IsSpanish ? "24 horas" : "24-hour";
    public static string ClockHint => IsSpanish ? "Formato de la hora del encabezado." : "Header time format.";
    public static string TvSettings => IsSpanish ? "Ajustes del TV" : "TV Settings";
    public static string TvSettingsHint => IsSpanish ? "Imagen, sonido, red, Bluetooth y el resto de opciones de Samsung." : "Picture, sound, network, Bluetooth, and Samsung system options.";
    public static string About => IsSpanish ? "Acerca de" : "About";
    public static string VersionPrefix => IsSpanish ? "Versión " : "Version ";
    public static string AboutHint => IsSpanish ? "TayroSmart TV, un inicio para televisores Samsung hecho por Tayrosoft." : "TayroSmart TV, a custom home screen for Samsung TVs by Tayrosoft.";
    public static string VetroHint => IsSpanish ? "Lo que informa Vetro, el servicio que gestiona esta TV: memoria, temperatura y privacidad." : "What Vetro, the service that manages this TV, reports: memory, temperature and privacy.";
    public static string VetroMissing => IsSpanish ? "No disponible" : "Not available";
    public static string VetroMemoryTitle => IsSpanish ? "Memoria" : "Memory";
    public static string VetroMemoryHint => IsSpanish ? "Memoria libre para apps. Con menos de 500 MB, Vetro cierra antes las apps que no usas." : "Memory free for apps. Under 500 MB, Vetro closes unused apps sooner.";
    public static string VetroTempTitle => IsSpanish ? "Temperatura" : "Temperature";
    public static string VetroTempHint => IsSpanish ? "Temperatura del procesador. Alrededor de 80 °C es normal en este televisor." : "Processor temperature. Around 80 °C is normal on this TV.";
    public static string VetroAppsTitle => IsSpanish ? "Apps en memoria" : "Apps in memory";
    public static string VetroAppsHint => IsSpanish ? "Las que más memoria usan. Samsung mantiene Netflix y YouTube abiertas para que arranquen al instante." : "The ones using the most memory. Samsung keeps Netflix and YouTube open so they start instantly.";
    public static string VetroPrivacyTitle => IsSpanish ? "Bloqueo de rastreo" : "Tracking blocker";
    public static string VetroPrivacyHint => IsSpanish ? "Dominios de anuncios y rastreo que Vetro bloquea en esta TV." : "Ad and tracking domains Vetro blocks on this TV.";
    public static string TvPrivacyTitle => IsSpanish ? "Privacidad de la TV" : "TV privacy";
    public static string TvPrivacyHint => IsSpanish ? "Lo que la TV comparte con Samsung, según Vetro. Solo se puede ver: se cambia en el Debloater de Vetro." : "What the TV shares with Samsung, as Vetro reads it. View only: change it in Vetro's Debloater.";
    public static string RecognitionTitle => IsSpanish ? "Reconocimiento de pantalla" : "Screen recognition";
    public static string RecognitionHint => IsSpanish ? "Los servicios de Samsung que reconocen lo que se ve en pantalla (ACR) e informan de ello." : "Samsung's services that recognise what is on screen (ACR) and report it.";
    public static string AdServicesTitle => IsSpanish ? "Anuncios y datos" : "Ads and data";
    public static string AdServicesHint => IsSpanish ? "Los demás servicios de anuncios y datos de Samsung que lista el Debloater de Vetro." : "Samsung's other ad and data services that Vetro's Debloater lists.";
    public static string HbbtvHint => IsSpanish ? "Las apps interactivas que mandan los canales (el botón rojo); también pueden enviar datos." : "The interactive apps channels send (the red button); they can send data too.";
    public static string AdIdTitle => IsSpanish ? "ID de publicidad" : "Advertising ID";
    public static string AdIdHint => IsSpanish ? "El identificador de Samsung para anuncios, guardado en la TV." : "Samsung's identifier for ads, kept on the TV.";
    public static string AdIdSaved => IsSpanish ? "Guardado" : "Saved";
    public static string AdIdNone => IsSpanish ? "No hay" : "None";
    public static string TvPlusTitle => IsSpanish ? "Consentimiento de TV Plus" : "TV Plus consent";
    public static string TvPlusHint => IsSpanish ? "Si se aceptó que Samsung TV Plus use los datos de visionado." : "Whether Samsung TV Plus was allowed to use viewing data.";
    public static string ConsentGiven => IsSpanish ? "Dado" : "Given";
    public static string ConsentNotGiven => IsSpanish ? "No dado" : "Not given";
    public static string DiagnosticsTitle => IsSpanish ? "Diagnóstico del sistema" : "System Diagnostics";
    public static string DiagnosticsHint => IsSpanish ? "Modelo, red, memoria y estado del TV en este momento." : "Hardware, network, RAM, telemetry and live status.";
    public static string ModelDisplay => IsSpanish ? "Modelo y pantalla" : "Model & display";
    public static string ModelDisplayHint => IsSpanish ? "Modelo de televisor y resolución de la interfaz." : "TV model and interface resolution.";
    public static string FirmwareTitle => IsSpanish ? "Firmware y SO" : "Firmware & OS";
    public static string FirmwareHint => IsSpanish ? "Versión del sistema operativo y firmware de Samsung." : "Samsung firmware and OS version.";
    public static string NoNetwork => IsSpanish ? "Sin red" : "No network";
    public static string IpAddressTitle => IsSpanish ? "Dirección IP y red" : "IP address & network";
    public static string IpAddressHint => IsSpanish ? "IP local de la TV y estado de conexión." : "TV local IP address and connection status.";
    public static string ProcessTitle => IsSpanish ? "Proceso y anfitrión" : "Process & host";
    public static string ProcessHint => IsSpanish ? "Paquete anfitrión y PID del lanzador." : "Host package and launcher process ID.";
    public static string MemoryTitle => IsSpanish ? "Memoria RAM" : "RAM memory";
    public static string MemoryHint => IsSpanish ? "Memoria física utilizada por el proceso en tiempo real." : "Physical memory in use by the process.";
    public static string UptimeTitle => IsSpanish ? "Tiempo encendido" : "Uptime";
    public static string UptimeHint => IsSpanish ? "Tiempo transcurrido desde que inició este proceso." : "Elapsed time since launcher started.";
    public static string TvInputTitle => IsSpanish ? "Entrada de video" : "Video input";
    public static string TvInputHint => IsSpanish ? "Fuente de video activa (TV o HDMI)." : "Active video source (TV or HDMI).";
    public static string TelemetryTitle => IsSpanish ? "Telemetría (Devlog)" : "Telemetry (Devlog)";
    public static string TelemetryPingHint => IsSpanish ? "Envía un ping de telemetría al Mac para comprobar la conexión." : "Pings host Mac to verify telemetry connection.";
    public static string ClearCacheTitle => IsSpanish ? "Limpiar caché de apps" : "Clear app cache";
    public static string ClearCacheHint => IsSpanish ? "Borra el índice de apps en disco para forzar reescaneo completo." : "Deletes cached app index to force full rescan.";
    public static string RecentEventsTitle => IsSpanish ? "Últimos eventos" : "Recent events";
    public static string RecentEventsHint => IsSpanish ? "Eventos recientes registrados por el sistema de logs." : "Recent events logged by the launcher.";

    public static string BillboardHint => IsSpanish ? "Portada: destacados, tus apps y filas de series y películas. En «Qué muestra la portada» eliges las filas. OK cambia a Sencillo." : "Featured: highlights, your apps and streaming rows. Choose the rows under \"What the shelf shows\". OK switches to Simple.";
    public static string SimpleHint => IsSpanish ? "Sencillo: tu fondo y la fila de apps, sin series ni películas. OK cambia a Portada." : "Simple: your wallpaper and the apps row, no series or movies. OK switches to Featured.";
    public static string RowToggleHint => IsSpanish ? "OK la muestra u oculta. → para cambiar su posición." : "OK to show or hide. → to reorder.";
    public static string ResetAppOrder => IsSpanish ? "Restablecer orden de apps" : "Reset app order";
    public static string CustomOrder => IsSpanish ? "Orden propio" : "Custom order";
    public static string AlphabeticalOrder => IsSpanish ? "Alfabético" : "Alphabetical";
    public static string ResetAppOrderHint => IsSpanish ? "Vuelve al orden alfabético y a las apps de fábrica de la fila. Para mover o quitar una app, mantén OK sobre ella en el inicio." : "Restores alphabetical order and the row's default apps. To move or remove an app, hold OK on it from Home.";

    // ---------- Weather & City Search
    public static string WeatherTitle => IsSpanish ? "Clima" : "Weather";
    public static string WeatherWord(int code)
        => LauncherLogic.WeatherWord(code, IsSpanish);
    public static string NowPrefix => IsSpanish ? "Ahora · " : "Now · ";
    public static string NowLabel => IsSpanish ? "Ahora" : "Now";
    public static string TodayLabel => IsSpanish ? "Hoy" : "Today";
    public static string FeelsLikeValue(string condition, int feel) =>
        IsSpanish ? condition + ", sensación de " + feel + "°" : condition + ", feels like " + feel + "°";
    public static string NextHoursIn(string city) => IsSpanish ? "Próximas horas en " + city : "Next hours in " + city;
    public static string NextDaysIn(string city) => IsSpanish ? "Próximos días en " + city : "Next days in " + city;
    public static string NoDataYet => IsSpanish ? "Sin datos todavía" : "No data yet";
    public static string NoWeatherDataYet => IsSpanish ? "Sin datos del clima todavía" : "No weather data yet";
    public static string CheckInternet => IsSpanish ? "Revisa la conexión a internet" : "Check your internet connection";
    public static string CheckInternetPeriod => IsSpanish ? "Revisa la conexión a internet." : "Check your internet connection.";
    public static string City => IsSpanish ? "Ciudad" : "City";
    public static string ApproxPrefix => IsSpanish ? "Aproximada · " : "Approximate · ";
    public static string CityHint => IsSpanish ? "De dónde se muestra el clima." : "Location used for weather.";
    public static string Unit => IsSpanish ? "Unidad" : "Unit";
    public static string UnitHint => IsSpanish ? "Grados Celsius o Fahrenheit." : "Degrees Celsius or Fahrenheit.";

    public static string SearchCityEllipsis => IsSpanish ? "Buscar ciudad…" : "Search city…";
    public static string SearchCityTitle => IsSpanish ? "Buscar ciudad" : "Search City";
    public static string SearchCityHint => IsSpanish ? "Cualquier ciudad del mundo, con el teclado en pantalla." : "Any city worldwide using the on-screen keyboard.";
    public static string ApproxByIp => IsSpanish ? "Aproximada por internet" : "Approximate via internet";
    public static string ApproxByIpHint => IsSpanish ? "Se adivina por tu conexión y puede marcar otra ciudad cercana; para precisión, elige o busca la tuya." : "Estimated from your IP connection; pick or search your city for exact results.";
    public static string ChosenViaSearchHint => IsSpanish ? "Ciudad elegida con la búsqueda." : "City selected via search.";
    public static string WeatherForCityHint(string city) => IsSpanish ? "Clima de " + city + "." : "Weather for " + city + ".";

    public static string TypeACityPlaceholder => IsSpanish ? "Escribe una ciudad" : "Type a city name";
    public static string SpaceKey => IsSpanish ? "Espacio" : "Space";
    public static string SearchKey => IsSpanish ? "Buscar" : "Search";
    public static string KeyboardHint => IsSpanish ? "Flechas para elegir letra, OK para escribirla. Atrás cancela." : "Arrow keys to select a letter, OK to type. Back cancels.";
    public static string Searching => IsSpanish ? "Buscando…" : "Searching…";
    public static string ResultsTitle => IsSpanish ? "Resultados" : "Results";
    public static string NoResults => IsSpanish ? "Sin resultados" : "No results";
    public static string TryAnotherName => IsSpanish ? "Prueba con otro nombre" : "Try another name";
    public static string NotFoundQuery(string q) => IsSpanish ? "No se encontró \"" + q + "\"." : "Could not find \"" + q + "\".";
    public static string UseWeatherOf(string city) => IsSpanish ? "Usar el clima de " + city + "." : "Use weather for " + city + ".";

    public static string HighLowLine(int max, int min) =>
        IsSpanish ? "Máxima: " + max + "°   Mínima: " + min + "°" : "High: " + max + "°   Low: " + min + "°";
    public static string HourlySummary(string rainTime, int wind, string unitW) =>
        IsSpanish
            ? (rainTime != null ? "Posible lluvia hacia las " + rainTime + "." : "Sin lluvia prevista en las próximas horas.") + " Viento de " + wind + " " + unitW + "."
            : (rainTime != null ? "Possible rain around " + rainTime + "." : "No rain expected in the coming hours.") + " Wind " + wind + " " + unitW + ".";
    public static string Forecast7Days => IsSpanish ? "Pronóstico para 7 días" : "7-Day Forecast";
    public static string UvIndexTitle => IsSpanish ? "Índice UV" : "UV Index";
    public static string UvLevel(double uv) =>
        IsSpanish
            ? (uv < 3 ? "Bajo" : uv < 6 ? "Moderado" : uv < 8 ? "Alto" : uv < 11 ? "Muy alto" : "Extremo") + " · máximo de hoy"
            : (uv < 3 ? "Low" : uv < 6 ? "Moderate" : uv < 8 ? "High" : uv < 11 ? "Very high" : "Extreme") + " · today's peak";
    public static string SunsetTitle => IsSpanish ? "Atardecer" : "Sunset";
    public static string SunriseTitle => IsSpanish ? "Amanecer" : "Sunrise";
    public static string WindTitle => IsSpanish ? "Viento" : "Wind";
    public static string FromDirection(string dir) => IsSpanish ? "Desde el " + dir : "From " + dir;
    public static string Compass(double deg)
    {
        var dirs = IsSpanish
            ? new[] { "N", "NE", "E", "SE", "S", "SO", "O", "NO" }
            : new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        return dirs[(int)Math.Round(((deg % 360) + 360) % 360 / 45) % 8];
    }
    public static string MoonTitle => IsSpanish ? "Luna" : "Moon";
    public static string MoonPhase(double f) =>
        IsSpanish
            ? (f < 0.03 || f > 0.97 ? "Luna nueva" : f < 0.22 ? "Luna creciente" : f < 0.28 ? "Cuarto creciente" : f < 0.47 ? "Gibosa creciente" : f < 0.53 ? "Luna llena" : f < 0.72 ? "Gibosa menguante" : f < 0.78 ? "Cuarto menguante" : "Luna menguante")
            : (f < 0.03 || f > 0.97 ? "New Moon" : f < 0.22 ? "Waxing Crescent" : f < 0.28 ? "First Quarter" : f < 0.47 ? "Waxing Gibbous" : f < 0.53 ? "Full Moon" : f < 0.72 ? "Waning Gibbous" : f < 0.78 ? "Last Quarter" : "Waning Crescent");
    public static string Illumination(int pct) => IsSpanish ? "Iluminación " + pct + "%" : "Illumination " + pct + "%";
    public static string FeelsLikeTitle => IsSpanish ? "Sensación" : "Feels Like";
    public static string FeelsLikeDesc(double feel, double actual) =>
        IsSpanish
            ? (feel > actual + 1 ? "Más cálida que la real." : feel < actual - 1 ? "Más fresca que la real." : "Igual a la real.")
            : (feel > actual + 1 ? "Warmer than actual." : feel < actual - 1 ? "Cooler than actual." : "Same as actual.");
    public static string HumidityTitle => IsSpanish ? "Humedad" : "Humidity";
    public static string HumidityDesc => IsSpanish ? "Humedad relativa del aire." : "Relative air humidity.";
    public static string RainTitle => IsSpanish ? "Lluvia" : "Rain";
    public static string RainDesc(int prob) => IsSpanish ? "Prevista hoy · " + prob + "% de probabilidad." : "Expected today · " + prob + "% chance.";
    public static string PressureTitle => IsSpanish ? "Presión" : "Pressure";
    public static string LowLabel => IsSpanish ? "Baja" : "Low";
    public static string HighLabel => IsSpanish ? "Alta" : "High";
    public static string BackKeyLabel => IsSpanish ? "Atrás" : "Back";
    public static string GoToHomeHint => IsSpanish ? "Ir al inicio" : "Back to Home";
    public static string CityAndUnitHint => IsSpanish ? "Ciudad y unidad" : "City & unit";
}
