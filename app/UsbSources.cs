// Ported from Vetro's launcher (dock/src/Core/UsbSources.cs, https://github.com/andrearicci93/vetro): the mount-table and drive-name
// parts, unchanged apart from the namespace and visibility; Labels() is Expand()'s naming. Used under the MIT License:
//
// MIT License
//
// Copyright (c) 2026 Vetro contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.


using System;
using System.Collections.Generic;
using System.Text;

/// <summary>A USB drive the TV has mounted: its mount point and the block device behind it, as the mount table gives them.</summary>
internal sealed class UsbDrive
{
    public readonly string MountPath;
    public readonly string Device;
    public UsbDrive(string mountPath, string device) { MountPath = mountPath; Device = device; }
}

/// <summary>
/// USB drives in the Inputs menu. Samsung's Source list shows a plugged-in drive as a source and opens it in My Contents with the
/// drive's name, mount point and the type "USB". Samsung's source cache keeps a drive after it is pulled out, so the drives come from
/// the mount table instead: the storage service mounts every drive at /opt/media/USBDrive, a letter and the partition number
/// (USBDriveA1).
/// </summary>
internal static class UsbSources
{
    /// <summary>At most this many drive tiles (a TV has two or three USB ports; a hub could add more).</summary>
    public const int MaxDrives = 4;

    public const string MountRoot = "/opt/media/USBDrive";

    /// <summary>The label of a drive whose name cannot be read.</summary>
    public const string DefaultLabel = "USB";

    private const int MaxNameLength = 32;

    /// <summary>A mount point as the TV names a USB partition: /opt/media/USBDrive, one capital letter, one to three digits.</summary>
    public static bool IsMountPath(string s)
    {
        if (s == null || !s.StartsWith(MountRoot, StringComparison.Ordinal)) return false;
        string rest = s.Substring(MountRoot.Length);
        if (rest.Length < 2 || rest.Length > 4 || rest[0] < 'A' || rest[0] > 'Z') return false;
        for (int i = 1; i < rest.Length; i++) if (rest[i] < '0' || rest[i] > '9') return false;
        return true;
    }

    /// <summary>
    /// The USB drives in a mount table (/proc/mounts: device, mount point, type, options), by mount point (USBDriveA1 before
    /// USBDriveB1), each once, at most <see cref="MaxDrives"/>. Lines of anything else are skipped.
    /// </summary>
    public static List<UsbDrive> ParseMounts(string text)
    {
        var byPath = new SortedDictionary<string, UsbDrive>(StringComparer.Ordinal);
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string[] f = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 2 || !IsMountPath(f[1]) || byPath.ContainsKey(f[1])) continue;
            byPath[f[1]] = new UsbDrive(f[1], f[0]);
        }
        var drives = new List<UsbDrive>();
        foreach (UsbDrive d in byPath.Values) { if (drives.Count >= MaxDrives) break; drives.Add(d); }
        return drives;
    }

    /// <summary>True when the mount table still holds this drive: checked again just before it is opened.</summary>
    public static bool Mounted(string mounts, string mountPath)
    {
        if (!IsMountPath(mountPath)) return false;
        foreach (string raw in (mounts ?? "").Split('\n'))
        {
            string[] f = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length >= 2 && f[1] == mountPath) return true;
        }
        return false;
    }

    /// <summary>The disk behind a partition device (/dev/sda1 is sda), where the kernel keeps its vendor and model; null for anything else.</summary>
    public static string BlockName(string device)
    {
        if (device == null || !device.StartsWith("/dev/sd", StringComparison.Ordinal)) return null;
        int end = 7;
        while (end < device.Length && device[end] >= 'a' && device[end] <= 'z') end++;
        if (end == 7 || end - 5 > 6) return null;
        for (int i = end; i < device.Length; i++) if (device[i] < '0' || device[i] > '9') return null;
        return device.Substring(5, end - 5);
    }

    /// <summary>
    /// The drive's vendor and model as one plain name ("SanDisk Ultra Fit"): letters, digits, spaces and . - _ only, spaces folded,
    /// at most 32 characters; null when nothing is left.
    /// </summary>
    public static string CleanName(string vendor, string model)
    {
        var sb = new StringBuilder();
        foreach (char c in ((vendor ?? "") + " " + (model ?? "")))
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
            if (ok) sb.Append(c);
            else if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
        }
        string name = sb.ToString().Trim();
        if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength).TrimEnd();
        return name.Length > 0 ? name : null;
    }

    /// <summary>
    /// Each drive's label, with its mount point: <paramref name="nameOf"/>'s name for the drive's device, "USB" when it has none;
    /// the same name twice gets a number ("SanDisk Ultra 2").
    /// </summary>
    public static List<(string label, string path)> Labels(IList<UsbDrive> drives, Func<string, string> nameOf)
    {
        var list = new List<(string label, string path)>();
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (UsbDrive d in drives ?? new UsbDrive[0])
        {
            if (list.Count >= MaxDrives || d == null || !IsMountPath(d.MountPath)) continue;
            string name = null;
            try { name = nameOf == null ? null : CleanName(nameOf(d.Device), null); }
            catch (Exception) { name = null; }
            string label = name ?? DefaultLabel;
            used.TryGetValue(label, out int seen);
            used[label] = seen + 1;
            if (seen > 0) label = label + " " + (seen + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            list.Add((label, d.MountPath));
        }
        return list;
    }
}
