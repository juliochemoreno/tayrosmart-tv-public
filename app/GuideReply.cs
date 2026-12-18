// Ported from Vetro (https://github.com/andrearicci93/vetro), tuner/src/Core/GuideReply.cs and the title clean-up of
// tuner/src/Core/GuideText.cs.
//
// MIT License
//
// Copyright (c) 2026 Andrea Ricci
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

public sealed class GuideEvent
{
    public long Start;      // Unix seconds, UTC
    public long Duration;   // seconds
    public string Title = "";
    public string Description = "";
    public long End => Start + Duration;
}

// The reply to IServiceGuide.GetProgramList (function code 1): the TV service's schedule of one channel for a window of time.
// It is Samsung's tagged tree (entry = tag 1 byte, kind 1 byte, length 4 bytes LE, body; kind 4 is a leaf, kind 8 a branch): one
// branch holding the result (a leaf) and the map, a branch whose children alternate: a leaf with the key and a branch with the
// programme. A programme's leaves: tag 2 start (u32), tag 3 duration (u32); under tag 6 a branch of strings, the title first.
public static class GuideReply
{
    const byte KindLeaf = 4, KindBranch = 8;
    const byte TagStart = 2, TagDuration = 3, TagTexts = 6;

    // The programmes in the reply, in the service's order (by start). False only when the shape is wrong, so "no data" (true and
    // no events) can be told from "garbled".
    public static bool Parse(byte[] reply, out List<GuideEvent> events)
    {
        events = new List<GuideEvent>();
        try
        {
            if (reply == null || !Header(reply, 0, reply.Length, out _, out byte kind, out int s, out int e) || kind != KindBranch) return false;
            int p = s;
            bool haveResult = false;
            while (p < e)
            {
                if (!Header(reply, p, e, out _, out byte ck, out int cs, out int ce)) return false;
                if (ck == KindLeaf && !haveResult) haveResult = true;
                else if (ck == KindBranch) return ReadMap(reply, cs, ce, events);
                p = ce;
            }
            return haveResult;
        }
        catch (Exception) { events.Clear(); return false; }
    }

    static bool ReadMap(byte[] b, int start, int end, List<GuideEvent> into)
    {
        int p = start;
        while (p < end)
        {
            if (!Header(b, p, end, out _, out byte kk, out _, out int ke) || kk != KindLeaf) return false;
            if (!Header(b, ke, end, out _, out byte vk, out int vs, out int ve) || vk != KindBranch) return false;
            var ev = ReadProgramme(b, vs, ve);
            if (ev != null) into.Add(ev);
            p = ve;
        }
        return true;
    }

    static GuideEvent ReadProgramme(byte[] b, int start, int end)
    {
        var ev = new GuideEvent();
        bool haveStart = false;
        int p = start;
        while (p < end)
        {
            if (!Header(b, p, end, out byte tag, out byte kind, out int s, out int e)) return null;
            if (kind == KindLeaf)
            {
                if (tag == TagStart && e - s >= 4) { ev.Start = U32(b, s); haveStart = true; }
                else if (tag == TagDuration && e - s >= 4) ev.Duration = U32(b, s);
            }
            else if (tag == TagTexts)
            {
                int q = s, index = 0;
                while (q < e && index < 2)
                {
                    if (!Header(b, q, e, out _, out byte ik, out int ts, out int te) || ik != KindLeaf) break;
                    string text = Encoding.BigEndianUnicode.GetString(b, ts, (te - ts) & ~1);
                    if (index == 0) ev.Title = Title(text); else ev.Description = Clean(text);
                    index++;
                    q = te;
                }
            }
            p = e;
        }
        return haveStart && ev.Duration > 0 ? ev : null;
    }

    // Broadcast text carries control characters and soft hyphens, and on some broadcasters a "Title^Genre" suffix.
    public static string Clean(string raw)
    {
        var sb = new StringBuilder();
        foreach (char c in raw ?? "") if (c >= ' ' && c != '\u007f' && c != '­' && !(c >= '\u0080' && c <= '\u009f')) sb.Append(c);
        return sb.ToString().Trim();
    }

    public static string Title(string raw)
    {
        string t = Clean(raw);
        int i = t.IndexOf('^');
        return i > 0 ? t.Substring(0, i).Trim() : t;
    }

    static bool Header(byte[] b, int pos, int end, out byte tag, out byte kind, out int bodyStart, out int bodyEnd)
    {
        tag = kind = 0; bodyStart = bodyEnd = 0;
        if (pos + 6 > end) return false;
        tag = b[pos]; kind = b[pos + 1];
        long len = U32(b, pos + 2);
        if (pos + 6 + len > end) return false;
        bodyStart = pos + 6; bodyEnd = (int)(pos + 6 + len);
        return true;
    }

    static long U32(byte[] b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);
}
