// Where the sound goes: the TV's speakers, an external output, a paired Bluetooth device. The same native calls as Vetro's launcher
// (dock/src/Native/Sound.cs and AudioOutputs.cs): libcapi-media-sound-manager-tv for the output in use, libcapi-network-bluetooth for the
// paired devices. Vetro makes them as root; whether an ordinary app may is decided by the TV, so every call is wrapped and its result
// kept in LastError: a refusal shows as "not available", never as a crash.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

static class AudioOut
{
    const string Sound = "libcapi-media-sound-manager-tv.so.0";
    const string Bt = "libcapi-network-bluetooth.so.0";
    const int ProfileA2dp = 2;

    [DllImport(Sound)] static extern int sound_manager_get_speaker_selection(out int type);
    [DllImport(Sound)] static extern int sound_manager_set_speaker_selection(int type);

    // The C callback returns a C99 bool (one byte); a plain bool would be marshalled as a 4-byte BOOL.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    delegate bool BondedCb(IntPtr deviceInfo, IntPtr userData);

    [DllImport(Bt)] static extern int bt_initialize();
    [DllImport(Bt)] static extern int bt_audio_initialize();
    [DllImport(Bt)] static extern int bt_adapter_foreach_bonded_device(BondedCb cb, IntPtr userData);
    [DllImport(Bt)] static extern int bt_audio_connect(string address, int profile);

    static bool btReady, audioReady;
    static BondedCb keep;       // the callback must outlive the call
    public static string LastError = "";

    /// <summary>The output in use (0 TV speakers, 5/6 Bluetooth, others external); -1 when it cannot be read.</summary>
    public static int Selection()
    {
        try { int rc = sound_manager_get_speaker_selection(out int type); if (rc == 0) return type; LastError = "get_speaker_selection rc=" + rc; }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }
        return -1;
    }

    public static bool Select(int type)
    {
        try { int rc = sound_manager_set_speaker_selection(type); if (rc != 0) LastError = "set_speaker_selection rc=" + rc; return rc == 0; }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return false; }
    }

    /// <summary>The paired Bluetooth devices; null when Bluetooth does not answer (off, or refused to this app).</summary>
    public static List<AudioDevice> Paired()
    {
        try
        {
            // A refusal is not kept: right after a boot the Bluetooth service may not be ready.
            if (!btReady) { int rc = bt_initialize(); btReady = rc == 0; if (rc != 0) LastError = "bt_initialize rc=" + rc; }
            InitAudio();
            var found = new List<AudioDevice>();
            keep = (info, user) =>
            {
                try { found.Add(Read(info)); } catch (Exception ex) { LastError = "device: " + ex.Message; }
                return true;
            };
            int r = bt_adapter_foreach_bonded_device(keep, IntPtr.Zero);
            if (r != 0) { LastError = "foreach_bonded_device rc=" + r; return null; }
            return found;
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return null; }
    }

    static void InitAudio()
    {
        if (audioReady) return;
        try { int rc = bt_audio_initialize(); audioReady = rc == 0; if (rc != 0) LastError = "bt_audio_initialize rc=" + rc; }
        catch (Exception ex) { audioReady = true; LastError = "bt_audio_initialize: " + ex.GetType().Name; }
    }

    public static bool Connect(string address)
    {
        try { InitAudio(); int rc = bt_audio_connect(address, ProfileA2dp); if (rc != 0) LastError = "bt_audio_connect rc=" + rc; return rc == 0; }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return false; }
    }

    // bt_device_info_s at its C offsets: char* address, char* name, bt_class_s {int major, int minor, int serviceMask}, char** uuids,
    // int count, bool paired, bool connected, bool authorized.
    static AudioDevice Read(IntPtr info)
    {
        int p = IntPtr.Size;
        var d = new AudioDevice { Address = Text(Marshal.ReadIntPtr(info, 0)), Name = Text(Marshal.ReadIntPtr(info, p)), MajorClass = Marshal.ReadInt32(info, 2 * p) };
        int off = 2 * p + 12;
        off = (off + p - 1) / p * p;      // the uuid list is a pointer: aligned
        off += p + 4;                     // the uuid list, then its count
        d.Connected = Marshal.ReadByte(info, off + 1) != 0;      // paired is at off, connected at off + 1
        return d;
    }

    static string Text(IntPtr s) => s == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(s);
}
