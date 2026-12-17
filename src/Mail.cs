using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace QuadPane
{
    // 메일(.eml) 한 부분 (MIME)
    class MimePart
    {
        public string Type = "text/plain";
        public Dictionary<string, string> Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Disposition = "";
        public Dictionary<string, string> DispParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string ContentId = "";
        public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
        public byte[] Body = new byte[0];
        public List<MimePart> Parts = new List<MimePart>();

        public string Header(string name)
        {
            foreach (KeyValuePair<string, string> h in Headers) if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)) return h.Value;
            return "";
        }

        public string FileName
        {
            get
            {
                string f;
                if (DispParams.TryGetValue("filename", out f) && f.Trim().Length > 0) return f.Trim();
                if (Params.TryGetValue("name", out f) && f.Trim().Length > 0) return f.Trim();
                return "";
            }
        }

        public string Charset { get { string c; return Params.TryGetValue("charset", out c) ? c : ""; } }
    }

    class MailAttachment
    {
        public string Name = "", Mime = "", ContentId = "";
        public byte[] Data = new byte[0];
        public bool Inline;   // 본문 그림(cid)으로 쓰여 첨부 목록에서 빠짐
    }

    // 메일 읽기 — 제목·주소·날짜·본문(HTML 또는 글자)·첨부
    class MailMessage
    {
        public string Subject = "", From = "", To = "", Cc = "", DateRaw = "";
        public DateTime? Date;
        public string Html, Text;
        public List<MailAttachment> Attachments = new List<MailAttachment>();
        public byte[] Raw;

        public List<MailAttachment> Files
        {
            get { return Attachments.FindAll(delegate (MailAttachment a) { return !a.Inline; }); }
        }

        public static MailMessage Load(string path)
        {
            return Parse(DocText.ReadAll(path, 200L * 1024 * 1024));
        }

        public static MailMessage Parse(byte[] raw)
        {
            MailMessage m = new MailMessage();
            m.Raw = raw;
            MimePart root = Mime.ParsePart(raw, 0, raw.Length, 0);
            m.Subject = Mime.Clean(root.Header("Subject"));
            m.From = Mime.Addresses(root.Header("From"));
            m.To = Mime.Addresses(root.Header("To"));
            m.Cc = Mime.Addresses(root.Header("Cc"));
            m.DateRaw = root.Header("Date").Trim();
            m.Date = Mime.ParseDate(m.DateRaw);
            List<string> htmls = new List<string>(), texts = new List<string>();
            Collect(root, htmls, texts, m.Attachments, 0);
            if (htmls.Count > 0) m.Html = string.Join("<hr>", htmls.ToArray());
            m.Text = string.Join("\r\n\r\n", texts.ToArray());
            // 본문 HTML이 cid:로 쓰는 그림은 첨부 목록에서 뺌
            if (m.Html != null)
                foreach (Match cm in Regex.Matches(m.Html, @"cid:([^""'\s)>]+)", RegexOptions.IgnoreCase))
                {
                    string k = cm.Groups[1].Value;
                    try { k = Uri.UnescapeDataString(k); } catch { }
                    k = k.Trim('<', '>');
                    foreach (MailAttachment a in m.Attachments) if (a.ContentId.Length > 0 && string.Equals(a.ContentId, k, StringComparison.OrdinalIgnoreCase)) a.Inline = true;
                }
            // 이름 정리: 비었으면 '첨부N.확장자', 확장자가 없으면 종류에 맞게
            for (int i = 0; i < m.Attachments.Count; i++)
            {
                MailAttachment a = m.Attachments[i];
                string name = Mime.SafeFileName(a.Name);
                string ext = Mime.ExtFor(a.Mime);
                if (name.Length == 0) name = "첨부" + (i + 1) + ext;
                else if (Path.GetExtension(name).Length == 0 && ext.Length > 0) name += ext;
                a.Name = name;
            }
            return m;
        }

        static void Collect(MimePart p, List<string> htmls, List<string> texts, List<MailAttachment> atts, int depth)
        {
            if (depth > 30) return;
            if (p.Type.StartsWith("multipart/"))
            {
                if (p.Type == "multipart/alternative" && p.Parts.Count > 0)
                {
                    MimePart best = null;
                    for (int i = p.Parts.Count - 1; i >= 0 && best == null; i--)
                        if (!IsAttachment(p.Parts[i]) && (p.Parts[i].Type == "text/html" || (p.Parts[i].Type.StartsWith("multipart/") && HasHtml(p.Parts[i], 0)))) best = p.Parts[i];
                    for (int i = p.Parts.Count - 1; i >= 0 && best == null; i--)
                        if (!IsAttachment(p.Parts[i]) && (p.Parts[i].Type == "text/plain" || p.Parts[i].Type.StartsWith("multipart/"))) best = p.Parts[i];
                    if (best == null) best = p.Parts[p.Parts.Count - 1];
                    Collect(best, htmls, texts, atts, depth + 1);
                    // 일정 초대처럼 대안 중에 파일로 둘 만한 것
                    foreach (MimePart c in p.Parts)
                        if (c != best && (c.Type == "text/calendar" || IsAttachment(c))) AddAttachment(c, atts);
                    return;
                }
                foreach (MimePart c in p.Parts) Collect(c, htmls, texts, atts, depth + 1);
                return;
            }
            if (!IsAttachment(p))
            {
                string s = Mime.DecodeText(p.Body, p.Charset);
                if (p.Type == "text/html") htmls.Add(s); else texts.Add(s);
                return;
            }
            AddAttachment(p, atts);
        }

        static bool HasHtml(MimePart p, int depth)
        {
            if (depth > 30) return false;
            if (p.Type == "text/html" && !IsAttachment(p)) return true;
            foreach (MimePart c in p.Parts) if (HasHtml(c, depth + 1)) return true;
            return false;
        }

        static bool IsAttachment(MimePart p)
        {
            if (p.Type.StartsWith("multipart/")) return false;
            bool isText = p.Type == "text/plain" || p.Type == "text/html";
            if (!isText) return true;
            if (p.Disposition == "attachment") return true;
            return p.FileName.Length > 0;
        }

        static void AddAttachment(MimePart p, List<MailAttachment> atts)
        {
            MailAttachment a = new MailAttachment();
            a.Name = p.FileName;
            a.Mime = p.Type;
            a.Data = p.Body ?? new byte[0];
            a.ContentId = p.ContentId.Trim().Trim('<', '>').Trim();
            if (a.Name.Length == 0 && p.Type == "message/rfc822")
            {
                try
                {
                    MimePart inner = Mime.ParsePart(a.Data, 0, a.Data.Length, 0);
                    string subj = Mime.SafeFileName(Mime.Clean(inner.Header("Subject")));
                    if (subj.Length > 0) a.Name = (subj.Length > 80 ? subj.Substring(0, 80) : subj) + ".eml";
                }
                catch { }
            }
            atts.Add(a);
        }

        // PDF 듀얼뷰어와 같은 파일 ID: SHA-256("mail" 0 메일바이트 0)의 앞 16바이트
        public string ContentHash()
        {
            byte[] tag = Encoding.UTF8.GetBytes("mail");
            byte[] all = new byte[tag.Length + 1 + Raw.Length + 1];
            Buffer.BlockCopy(tag, 0, all, 0, tag.Length);
            Buffer.BlockCopy(Raw, 0, all, tag.Length + 1, Raw.Length);
            byte[] h;
            using (SHA256 sha = SHA256.Create()) h = sha.ComputeHash(all);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 16; i++) sb.Append(h[i].ToString("X2"));
            return sb.ToString();
        }

        public string DateText()
        {
            if (Date == null) return DateRaw;
            return Date.Value.ToString("yyyy년 M월 d일 dddd tt h:mm", new CultureInfo("ko-KR"));
        }
    }

    // MIME 해석 도우미
    static class Mime
    {
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static MimePart ParsePart(byte[] d, int start, int end, int depth)
        {
            MimePart p = new MimePart();
            int bodyStart;
            int headEnd = FindHeaderEnd(d, start, end, out bodyStart);
            ParseHeaders(d, start, headEnd, p.Headers);
            string ct = p.Header("Content-Type");
            string main;
            ParseParams(ct, out main, p.Params);
            p.Type = main.Length > 0 && main.IndexOf('/') > 0 ? main.ToLowerInvariant() : "text/plain";
            string disp;
            ParseParams(p.Header("Content-Disposition"), out disp, p.DispParams);
            p.Disposition = disp.ToLowerInvariant();
            p.ContentId = p.Header("Content-ID");
            string cte = p.Header("Content-Transfer-Encoding").Trim().ToLowerInvariant();

            string boundary;
            if (p.Type.StartsWith("multipart/") && depth < 30 && p.Params.TryGetValue("boundary", out boundary) && boundary.Length > 0)
            {
                foreach (int[] seg in SplitParts(d, bodyStart, end, boundary))
                    p.Parts.Add(ParsePart(d, seg[0], seg[1], depth + 1));
                if (p.Parts.Count > 0) return p;
                p.Type = "text/plain";
            }
            p.Body = DecodeTransfer(d, bodyStart, end, cte);
            return p;
        }

        static int FindHeaderEnd(byte[] d, int start, int end, out int bodyStart)
        {
            // 빈 줄 바로 앞이 머리글 끝 (처음부터 빈 줄이면 머리글 없음)
            if (start < end && (d[start] == '\n' || (d[start] == '\r' && start + 1 < end && d[start + 1] == '\n')))
            {
                bodyStart = d[start] == '\n' ? start + 1 : start + 2;
                return start;
            }
            for (int i = start; i < end; i++)
            {
                if (d[i] != '\n') continue;
                int j = i + 1;
                if (j < end && d[j] == '\r') j++;
                if (j < end && d[j] == '\n') { bodyStart = j + 1; return i + 1; }
                if (j >= end) break;
            }
            bodyStart = end;
            return end;
        }

        static void ParseHeaders(byte[] d, int start, int end, List<KeyValuePair<string, string>> headers)
        {
            List<string> lines = new List<string>();
            int i = start;
            while (i < end)
            {
                int e = i;
                while (e < end && d[e] != '\n') e++;
                int le = e;
                if (le > i && d[le - 1] == '\r') le--;
                string line = HeaderBytes(d, i, le - i);
                if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && lines.Count > 0) lines[lines.Count - 1] += line;
                else if (line.Length > 0) lines.Add(line);
                i = e + 1;
            }
            foreach (string l in lines)
            {
                int c = l.IndexOf(':');
                if (c <= 0) continue;
                headers.Add(new KeyValuePair<string, string>(l.Substring(0, c).Trim(), l.Substring(c + 1).Trim()));
            }
        }

        // 머리글은 보통 ASCII지만 한국 메일은 날것의 EUC-KR·UTF-8이 섞여 오기도 함
        static string HeaderBytes(byte[] d, int off, int len)
        {
            bool hi = false;
            for (int i = off; i < off + len; i++) if (d[i] > 127) { hi = true; break; }
            if (!hi) return Latin1.GetString(d, off, len);
            try { return new UTF8Encoding(false, true).GetString(d, off, len); }
            catch (DecoderFallbackException) { }
            try { return Encoding.GetEncoding(949).GetString(d, off, len); }
            catch { return Latin1.GetString(d, off, len); }
        }

        static List<int[]> SplitParts(byte[] d, int start, int end, string boundary)
        {
            byte[] b = Latin1.GetBytes("--" + boundary);
            List<int[]> res = new List<int[]>();
            int partStart = -1;
            int i = start;
            while (i < end)
            {
                int e = i;
                while (e < end && d[e] != '\n') e++;
                if (e - i >= b.Length && Starts(d, i, b))
                {
                    int k = i + b.Length;
                    bool close = k + 1 < e + 1 && k + 1 < end && d[k] == '-' && d[k + 1] == '-';
                    int t = close ? k + 2 : k;
                    bool ok = true;
                    for (int q = t; q < e; q++) if (d[q] != ' ' && d[q] != '\t' && d[q] != '\r') { ok = false; break; }
                    if (ok)
                    {
                        if (partStart >= 0)
                        {
                            int pe = i;
                            if (pe > partStart && d[pe - 1] == '\n') pe--;
                            if (pe > partStart && d[pe - 1] == '\r') pe--;
                            res.Add(new int[] { partStart, Math.Max(partStart, pe) });
                        }
                        if (close) return res;
                        partStart = Math.Min(end, e + 1);
                    }
                }
                i = e + 1;
            }
            if (partStart >= 0 && partStart < end) res.Add(new int[] { partStart, end });
            return res;
        }

        static bool Starts(byte[] d, int at, byte[] p)
        {
            if (at + p.Length > d.Length) return false;
            for (int i = 0; i < p.Length; i++) if (d[at + i] != p[i]) return false;
            return true;
        }

        static byte[] DecodeTransfer(byte[] d, int start, int end, string cte)
        {
            int len = Math.Max(0, end - start);
            if (cte == "base64") return Base64(d, start, len);
            if (cte == "quoted-printable") return QuotedPrintable(d, start, len, false);
            byte[] r = new byte[len];
            Buffer.BlockCopy(d, start, r, 0, len);
            return r;
        }

        static byte[] Base64(byte[] d, int start, int len)
        {
            StringBuilder sb = new StringBuilder(len);
            for (int i = start; i < start + len; i++)
            {
                char c = (char)d[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/') sb.Append(c);
                else if (c == '-') sb.Append('+');
                else if (c == '_') sb.Append('/');
            }
            return B64(sb.ToString());
        }

        static byte[] B64(string s)
        {
            s = s.Replace("=", "");
            int rem = s.Length % 4;
            if (rem == 1) s = s.Substring(0, s.Length - 1);
            else if (rem > 1) s += new string('=', 4 - rem);
            try { return Convert.FromBase64String(s); }
            catch { return new byte[0]; }
        }

        static int Hex(int c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        static byte[] QuotedPrintable(byte[] d, int start, int len, bool header)
        {
            MemoryStream ms = new MemoryStream(len);
            int end = start + len;
            for (int i = start; i < end; i++)
            {
                byte c = d[i];
                if (header && c == '_') { ms.WriteByte(32); continue; }
                if (c != '=') { ms.WriteByte(c); continue; }
                if (i + 1 < end && d[i + 1] == '\n') { i += 1; continue; }
                if (i + 2 < end && d[i + 1] == '\r' && d[i + 2] == '\n') { i += 2; continue; }
                // '=' 뒤 줄 끝 공백 → 줄 이음
                int k = i + 1;
                while (k < end && (d[k] == ' ' || d[k] == '\t')) k++;
                if (k < end && (d[k] == '\r' || d[k] == '\n') && k > i + 1) { i = d[k] == '\r' && k + 1 < end && d[k + 1] == '\n' ? k + 1 : k; continue; }
                if (i + 2 < end)
                {
                    int h1 = Hex(d[i + 1]), h2 = Hex(d[i + 2]);
                    if (h1 >= 0 && h2 >= 0) { ms.WriteByte((byte)(h1 * 16 + h2)); i += 2; continue; }
                }
                ms.WriteByte(c);
            }
            return ms.ToArray();
        }

        // ---------- 문자 집합 ----------
        public static Encoding Enc(string cs)
        {
            cs = (cs ?? "").Trim().Trim('"', '\'').ToLowerInvariant();
            int star = cs.IndexOf('*');
            if (star > 0) cs = cs.Substring(0, star);
            if (cs.Length == 0) return null;
            try
            {
                switch (cs)
                {
                    case "ks_c_5601-1987": case "ks_c_5601": case "ks_c_5601-1989": case "ksc5601": case "ksc_5601": case "euc-kr": case "euckr": case "cp949":
                    case "x-windows-949": case "windows-949": case "ms949": case "korean": case "uhc": case "x-euc-kr":
                        return Encoding.GetEncoding(949);
                    case "utf8": case "unicode-1-1-utf-8": case "x-unicode20utf8": return Encoding.UTF8;
                    case "us-ascii": case "ascii": case "ansi_x3.4-1968": return Encoding.UTF8;   // 잘못 붙은 표시가 많아 UTF-8로 (ASCII는 같음)
                    case "latin1": case "iso8859-1": return Latin1;
                }
                return Encoding.GetEncoding(cs);
            }
            catch { return null; }
        }

        public static string DecodeText(byte[] b, string charset)
        {
            if (b == null || b.Length == 0) return "";
            Encoding e = Enc(charset);
            if (e == null) return DocText.Decode(b, false);
            if (e.CodePage == 65001)
            {
                try { return new UTF8Encoding(false, true).GetString(b); }
                catch (DecoderFallbackException) { return DocText.Decode(b, false); }
            }
            try
            {
                string s = e.GetString(b);
                if (s.Length > 0 && s[0] == '﻿') s = s.Substring(1);
                return s;
            }
            catch { return DocText.Decode(b, false); }
        }

        // ---------- 머리글 값 ----------
        static readonly Regex EncodedWord = new Regex(@"=\?([^?\s]+)\?([BbQq])\?([^?\s]*)\?=");

        // RFC 2047 — 공백만 두고 이어진 인코딩 단어는 공백을 버리고, 같은 문자 집합이면 바이트를 합쳐 풀어야 글자가 깨지지 않음
        public static string DecodeWords(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf("=?", StringComparison.Ordinal) < 0) return s ?? "";
            StringBuilder sb = new StringBuilder();
            int pos = 0;
            bool prevWord = false;
            string runCs = null;
            MemoryStream run = null;
            foreach (Match m in EncodedWord.Matches(s))
            {
                string between = s.Substring(pos, m.Index - pos);
                bool join = prevWord && between.Trim().Length == 0;
                string cs = m.Groups[1].Value;
                if (!(join && run != null && string.Equals(runCs, cs, StringComparison.OrdinalIgnoreCase)))
                {
                    if (run != null) { sb.Append(DecodeText(run.ToArray(), runCs)); run = null; }
                    if (!join) sb.Append(between);
                    run = new MemoryStream();
                    runCs = cs;
                }
                string txt = m.Groups[3].Value;
                byte[] part = m.Groups[2].Value.ToUpperInvariant() == "B" ? B64(txt) : QuotedPrintable(Latin1.GetBytes(txt), 0, txt.Length, true);
                run.Write(part, 0, part.Length);
                pos = m.Index + m.Length;
                prevWord = true;
            }
            if (run != null) sb.Append(DecodeText(run.ToArray(), runCs));
            sb.Append(s.Substring(pos));
            return sb.ToString();
        }

        public static string Clean(string s)
        {
            s = DecodeWords(s ?? "");
            s = Regex.Replace(s, @"[\r\n\t]+", " ");
            return s.Trim();
        }

        // "이름" <주소>, ... → 이름 <주소>, ...
        public static string Addresses(string s)
        {
            s = Clean(s);
            s = Regex.Replace(s, "\"([^\"]*)\"", delegate (Match m) { return m.Groups[1].Value.Replace("\\\\", "\\").Trim(); });
            s = Regex.Replace(s, @"\s+", " ");
            s = Regex.Replace(s, @"\s*,\s*", ", ");
            return s.Trim().Trim(',').Trim();
        }

        // Content-Type·Content-Disposition 값과 매개변수 (RFC 2231 이어 붙이기·인코딩 포함)
        public static void ParseParams(string value, out string main, Dictionary<string, string> ps)
        {
            main = "";
            if (string.IsNullOrEmpty(value)) return;
            List<string> parts = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool q = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '"') q = !q;
                if (c == '\\' && q && i + 1 < value.Length) { cur.Append(c).Append(value[++i]); continue; }
                if (c == ';' && !q) { parts.Add(cur.ToString()); cur.Length = 0; continue; }
                cur.Append(c);
            }
            parts.Add(cur.ToString());
            main = parts[0].Trim();
            Dictionary<string, SortedDictionary<int, KeyValuePair<string, bool>>> multi = new Dictionary<string, SortedDictionary<int, KeyValuePair<string, bool>>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < parts.Count; i++)
            {
                string p = parts[i];
                int eq = p.IndexOf('=');
                if (eq <= 0) continue;
                string name = p.Substring(0, eq).Trim().ToLowerInvariant();
                string v = p.Substring(eq + 1).Trim();
                if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') v = v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
                bool enc = name.EndsWith("*");
                if (enc) name = name.Substring(0, name.Length - 1);
                int idx = 0;
                int st = name.IndexOf('*');
                if (st > 0)
                {
                    int n;
                    if (int.TryParse(name.Substring(st + 1), out n)) idx = n;
                    name = name.Substring(0, st);
                }
                SortedDictionary<int, KeyValuePair<string, bool>> l;
                if (!multi.TryGetValue(name, out l)) { l = new SortedDictionary<int, KeyValuePair<string, bool>>(); multi[name] = l; }
                l[idx] = new KeyValuePair<string, bool>(v, enc);
            }
            foreach (KeyValuePair<string, SortedDictionary<int, KeyValuePair<string, bool>>> kv in multi)
            {
                bool anyEnc = false;
                foreach (KeyValuePair<string, bool> seg in kv.Value.Values) if (seg.Value) anyEnc = true;
                string res;
                if (!anyEnc)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (KeyValuePair<string, bool> seg in kv.Value.Values) sb.Append(seg.Key);
                    res = DecodeWords(sb.ToString());
                }
                else
                {
                    string charset = "";
                    MemoryStream bytes = new MemoryStream();
                    bool first = true;
                    foreach (KeyValuePair<string, bool> seg in kv.Value.Values)
                    {
                        string sv = seg.Key;
                        if (seg.Value && first)
                        {
                            int a = sv.IndexOf('\''), b = a >= 0 ? sv.IndexOf('\'', a + 1) : -1;
                            if (a >= 0 && b > a) { charset = sv.Substring(0, a); sv = sv.Substring(b + 1); }
                        }
                        first = false;
                        byte[] bb = seg.Value ? Percent(sv) : Latin1.GetBytes(sv);
                        bytes.Write(bb, 0, bb.Length);
                    }
                    res = DecodeText(bytes.ToArray(), charset);
                }
                ps[kv.Key] = res;
            }
        }

        static byte[] Percent(string s)
        {
            MemoryStream ms = new MemoryStream();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '%' && i + 2 < s.Length && Hex(s[i + 1]) >= 0 && Hex(s[i + 2]) >= 0) { ms.WriteByte((byte)(Hex(s[i + 1]) * 16 + Hex(s[i + 2]))); i += 2; }
                else
                {
                    byte[] b = Encoding.UTF8.GetBytes(s[i].ToString());
                    ms.Write(b, 0, b.Length);
                }
            }
            return ms.ToArray();
        }

        // ---------- 날짜 (RFC 2822) ----------
        static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

        public static DateTime? ParseDate(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            string t = Regex.Replace(s, @"\([^)]*\)", " ");
            int comma = t.IndexOf(',');
            if (comma >= 0 && comma < 10) t = t.Substring(comma + 1);
            Match m = Regex.Match(t, @"(\d{1,2})\s+([A-Za-z]{3})[A-Za-z]*\.?\s+(\d{2,4})\s+(\d{1,2}):(\d{2})(?::(\d{2}))?\s*([+-]\d{4}|[A-Za-z]{1,5})?");
            if (m.Success)
            {
                int day = int.Parse(m.Groups[1].Value);
                int mon = Array.IndexOf(Months, m.Groups[2].Value.ToLowerInvariant()) + 1;
                int year = int.Parse(m.Groups[3].Value);
                if (year < 100) year += year < 50 ? 2000 : 1900;
                int hh = int.Parse(m.Groups[4].Value), mm = int.Parse(m.Groups[5].Value);
                int ss = m.Groups[6].Success ? int.Parse(m.Groups[6].Value) : 0;
                if (mon < 1 || day < 1 || day > 31 || hh > 23 || mm > 59 || ss > 60) return null;
                TimeSpan off = Zone(m.Groups[7].Success ? m.Groups[7].Value : "");
                try
                {
                    DateTimeOffset dto = new DateTimeOffset(year, mon, Math.Min(day, DateTime.DaysInMonth(year, mon)), hh, mm, Math.Min(59, ss), off);
                    return dto.LocalDateTime;
                }
                catch { return null; }
            }
            DateTime d;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d)) return d.ToLocalTime();
            return null;
        }

        static TimeSpan Zone(string z)
        {
            z = (z ?? "").Trim().ToUpperInvariant();
            if (z.Length == 5 && (z[0] == '+' || z[0] == '-'))
            {
                int h, m;
                if (int.TryParse(z.Substring(1, 2), out h) && int.TryParse(z.Substring(3, 2), out m))
                {
                    TimeSpan t = new TimeSpan(h, m, 0);
                    return z[0] == '-' ? -t : t;
                }
            }
            switch (z)
            {
                case "KST": return TimeSpan.FromHours(9);
                case "JST": return TimeSpan.FromHours(9);
                case "EST": return TimeSpan.FromHours(-5);
                case "EDT": return TimeSpan.FromHours(-4);
                case "CST": return TimeSpan.FromHours(-6);
                case "CDT": return TimeSpan.FromHours(-5);
                case "MST": return TimeSpan.FromHours(-7);
                case "MDT": return TimeSpan.FromHours(-6);
                case "PST": return TimeSpan.FromHours(-8);
                case "PDT": return TimeSpan.FromHours(-7);
            }
            return TimeSpan.Zero;
        }

        // ---------- 파일 이름 ----------
        public static string SafeFileName(string n)
        {
            string s = CleanName(n);
            if (s.Length > 180) s = s.Substring(s.Length - 180);
            return s;
        }

        // 파일 이름에 못 쓰는 글자만 바꿈 (길이는 그대로)
        public static string CleanName(string n)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in n ?? "")
            {
                if (c < 32 || c == 127 || c == '‎' || c == '‏' || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩')) continue;
                sb.Append("\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
            }
            return sb.ToString().Trim().Trim('.').Trim();
        }

        static readonly Dictionary<string, string> MimeExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "application/pdf", ".pdf" }, { "image/jpeg", ".jpg" }, { "image/jpg", ".jpg" }, { "image/pjpeg", ".jpg" }, { "image/png", ".png" }, { "image/gif", ".gif" },
            { "image/bmp", ".bmp" }, { "image/webp", ".webp" }, { "image/tiff", ".tif" }, { "text/plain", ".txt" }, { "text/html", ".html" },
            { "text/csv", ".csv" }, { "message/rfc822", ".eml" }, { "text/calendar", ".ics" }, { "application/zip", ".zip" },
            { "application/x-zip-compressed", ".zip" }, { "application/ms-tnef", ".dat" }, { "application/vnd.ms-tnef", ".dat" },
            { "application/msword", ".doc" }, { "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx" },
            { "application/vnd.ms-excel", ".xls" }, { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx" },
            { "application/vnd.ms-powerpoint", ".ppt" }, { "application/vnd.openxmlformats-officedocument.presentationml.presentation", ".pptx" },
            { "application/x-hwp", ".hwp" }, { "application/haansofthwp", ".hwp" }, { "application/vnd.hancom.hwp", ".hwp" }, { "application/hwp+zip", ".hwpx" },
            { "application/vnd.hancom.hwpx", ".hwpx" }
        };

        public static string ExtFor(string mime)
        {
            string e;
            return MimeExt.TryGetValue((mime ?? "").Split(';')[0].Trim(), out e) ? e : "";
        }
    }

    // 메일 본문을 HTML 문서로 (PDF·미리보기 공용) — 스크립트·외부 연결은 모두 뺌
    static class MailHtml
    {
        public const string BaseFont = "\"Malgun Gothic\",\"맑은 고딕\",\"Apple SD Gothic Neo\",\"Noto Sans KR\",\"Noto Sans CJK KR\",\"Nanum Gothic\",sans-serif";
        const string Csp = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; font-src data:";

        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public class Cleaned { public string Styles = "", Body = "", BodyStyle = ""; public int Blocked; }

        // forPrint: Edge로 PDF 만들 때 (A4 여백), 아니면 미리보기 창
        public static string Build(MailMessage m, bool forPrint)
        {
            Cleaned c = null;
            string text = m.Text ?? "";
            if (m.Html != null)
            {
                try { c = Clean(m.Html, m.Attachments); }
                catch (RegexMatchTimeoutException)
                {
                    // 비정상적으로 꼬인 HTML: 글자만
                    c = null;
                    if (text.Trim().Length == 0) text = System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(m.Html, @"<(br|/p|/div|/tr)[^>]*>", "\n", RegexOptions.IgnoreCase), "<[^>]*>", ""));
                }
            }
            List<MailAttachment> files = m.Files;
            List<string> at = new List<string>();
            foreach (MailAttachment a in files) at.Add(a.Name + " (" + Ui.Size(a.Data.Length) + ")");
            const string td = "font-size:13px;line-height:1.5;padding:2px 0;vertical-align:top;border:0;background:none";
            StringBuilder h = new StringBuilder();
            h.Append("<div style=\"font-family:").Append(Esc(BaseFont)).Append(";color:#111;margin:0 0 18px;padding:0 0 12px;border-bottom:2px solid #1f3b4d;line-height:1.5;text-align:left\">");
            h.Append("<div style=\"font-size:20px;font-weight:700;line-height:1.35;margin:0 0 8px;word-break:break-all\">").Append(Esc(m.Subject.Length > 0 ? m.Subject : "(제목 없음)")).Append("</div>");
            h.Append("<table style=\"border-collapse:collapse;margin:0;width:auto;border:0\">");
            Row(h, td, "보낸 사람", m.From);
            Row(h, td, "받는 사람", m.To);
            Row(h, td, "참조", m.Cc);
            Row(h, td, "날짜", m.DateText());
            Row(h, td, "첨부", string.Join(", ", at.ToArray()));
            h.Append("</table>");
            if (c != null && c.Blocked > 0)
                h.Append("<div style=\"font-size:12px;color:#8a5a00;margin-top:6px\">외부 이미지 ").Append(c.Blocked).Append("개는 표시하지 않았습니다 (보낸 쪽이 메일 열람 여부를 알 수 없도록 막음).</div>");
            h.Append("</div>");
            string body = c != null
                ? "<div class=\"pdv-mail\" style=\"" + Esc(c.BodyStyle) + "\">" + c.Body + "</div>"
                : "<div style=\"white-space:pre-wrap;word-break:break-word;font-size:14px\">" + Esc(text) + "</div>";
            StringBuilder d = new StringBuilder();
            d.Append("<!DOCTYPE html><html lang=\"ko\"><head><meta charset=\"utf-8\">");
            if (forPrint) d.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(Csp).Append("\">");
            else d.Append("<meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\">");
            d.Append("<title>").Append(Esc(m.Subject)).Append("</title>");
            d.Append("<style>");
            if (forPrint) d.Append("@page{size:A4;margin:15mm 14mm}");
            d.Append("html,body{margin:0;padding:0;background:#fff}body{font-family:").Append(BaseFont)
             .Append(";font-size:14px;line-height:1.5;color:#111;word-wrap:break-word;overflow-wrap:break-word}img{max-width:100%}pre{white-space:pre-wrap}");
            if (!forPrint) d.Append("body{padding:14px 16px}");
            d.Append("</style>");
            if (c != null) d.Append(c.Styles);
            d.Append("</head><body>").Append(h).Append(body).Append("</body></html>");
            return d.ToString();
        }

        static void Row(StringBuilder h, string td, string k, string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            h.Append("<tr><td style=\"").Append(td).Append(";color:#5b6b78;padding-right:14px;white-space:nowrap\">").Append(Esc(k)).Append("</td><td style=\"")
             .Append(td).Append(";color:#111;word-break:break-all\">").Append(Esc(v)).Append("</td></tr>");
        }

        static readonly Regex StyleRe = new Regex(@"<style\b[^>]*>(.*?)</style\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(4));
        static readonly Regex CommentRe = new Regex(@"<!--.*?-->", RegexOptions.Singleline, TimeSpan.FromSeconds(4));
        static readonly Regex DropWithContent = new Regex(@"<(script|noscript|iframe|frameset|object|embed|applet|audio|video|template|title|textarea|select|button|head|xml|svg|math)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(4));
        static readonly Regex DropTag = new Regex(@"</?(script|noscript|iframe|frame|frameset|object|embed|applet|link|meta|base|audio|video|source|track|template|portal|input|button|select|option|textarea|dialog|map|area|title|form|param|head|html|xml|svg|math|body)\b[^>]*>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(4));
        static readonly Regex TagRe = new Regex(@"<([a-zA-Z][a-zA-Z0-9:-]*)((?:\s+[^\s=/>]+(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s""'>]+))?)*)\s*(/?)>", RegexOptions.Singleline, TimeSpan.FromSeconds(4));
        static readonly Regex AttrRe = new Regex(@"([^\s=/>]+)(?:\s*=\s*(""[^""]*""|'[^']*'|[^\s""'>]+))?", RegexOptions.Singleline, TimeSpan.FromSeconds(4));
        static readonly Regex BodyRe = new Regex(@"<body\b([^>]*)>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(4));

        public static Cleaned Clean(string src, List<MailAttachment> atts)
        {
            Cleaned res = new Cleaned();
            Dictionary<string, MailAttachment> cid = new Dictionary<string, MailAttachment>(StringComparer.OrdinalIgnoreCase);
            foreach (MailAttachment a in atts) if (a.ContentId.Length > 0 && !cid.ContainsKey(a.ContentId)) cid[a.ContentId] = a;
            string html = src ?? "";
            StringBuilder styles = new StringBuilder();
            html = StyleRe.Replace(html, delegate (Match m)
            {
                string css = m.Groups[1].Value.Replace("<!--", "").Replace("-->", "");
                styles.Append("<style>").Append(CleanCss(css, cid).Replace("</", "<\\/")).Append("</style>");
                return "";
            });
            res.Styles = styles.ToString();
            html = CommentRe.Replace(html, "");
            // 본문 요소의 속성 (배경·글자색)
            Match bm = BodyRe.Match(html);
            string bodyAttrs = bm.Success ? bm.Groups[1].Value : "";
            if (bm.Success)
            {
                html = html.Substring(bm.Index + bm.Length);
                int close = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
                if (close >= 0) html = html.Substring(0, close);
            }
            html = DropWithContent.Replace(html, "");
            html = DropTag.Replace(html, "");
            int blocked = 0;
            html = TagRe.Replace(html, delegate (Match m) { return CleanTag(m, cid, ref blocked); });
            res.Blocked = blocked;
            res.Body = html;
            string bs = "";
            foreach (Match a in AttrRe.Matches(bodyAttrs))
            {
                string n = a.Groups[1].Value.ToLowerInvariant(), v = Unq(a.Groups[2].Value);
                if (n == "bgcolor") bs = "background-color:" + v + ";" + bs;
                else if (n == "text") bs = "color:" + v + ";" + bs;
                else if (n == "style") bs += v;
            }
            res.BodyStyle = CleanCss(bs, cid);
            return res;
        }

        static string Unq(string v)
        {
            if (v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[v.Length - 1] == v[0]) v = v.Substring(1, v.Length - 2);
            return System.Net.WebUtility.HtmlDecode(v);
        }

        delegate string TagFn(Match m);

        static string CleanTag(Match m, Dictionary<string, MailAttachment> cid, ref int blocked)
        {
            string tag = m.Groups[1].Value;
            string lower = tag.ToLowerInvariant();
            List<KeyValuePair<string, string>> attrs = new List<KeyValuePair<string, string>>();
            foreach (Match a in AttrRe.Matches(m.Groups[2].Value))
            {
                string n = a.Groups[1].Value, nl = n.ToLowerInvariant();
                string v = a.Groups[2].Success ? Unq(a.Groups[2].Value) : null;
                string vs = (v ?? "").Replace(" ", "").Replace("\t", "").Replace("\n", "").Replace("\r", "").ToLowerInvariant();
                if (nl.StartsWith("on") || nl == "srcset" || nl == "formaction" || nl == "ping" || nl == "background" || nl == "lowsrc" || nl == "dynsrc"
                    || nl == "action" || nl == "xmlns" || nl.StartsWith("xmlns:") || nl == "datasrc" || nl == "datafld" || nl == "contenteditable") continue;
                if ((nl == "href" || nl == "xlink:href" || nl == "src") && (vs.StartsWith("javascript:") || vs.StartsWith("vbscript:") || vs.StartsWith("data:text"))) continue;
                if (nl == "style") v = CleanCss(v ?? "", cid);
                attrs.Add(new KeyValuePair<string, string>(n, v));
            }
            if (lower == "img")
            {
                string src = "", alt = "", w = "", h = "";
                int si = -1;
                for (int i = 0; i < attrs.Count; i++)
                {
                    string nl = attrs[i].Key.ToLowerInvariant();
                    if (nl == "src") { src = (attrs[i].Value ?? "").Trim(); si = i; }
                    else if (nl == "alt") alt = attrs[i].Value ?? "";
                    else if (nl == "width") w = attrs[i].Value ?? "";
                    else if (nl == "height") h = attrs[i].Value ?? "";
                }
                if (src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
                {
                    string u = FromCid(src, cid);
                    if (u != null) { attrs[si] = new KeyValuePair<string, string>("src", u); return Rebuild(tag, attrs, m.Groups[3].Value); }
                    return Placeholder(alt, w, h, false, ref blocked);
                }
                if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return Rebuild(tag, attrs, m.Groups[3].Value);
                if (src.Length == 0) return "";
                return Placeholder(alt, w, h, true, ref blocked);
            }
            if (lower == "a")
                for (int i = 0; i < attrs.Count; i++)
                    if (attrs[i].Key.ToLowerInvariant() == "target") attrs.RemoveAt(i--);
            return Rebuild(tag, attrs, m.Groups[3].Value);
        }

        static string Rebuild(string tag, List<KeyValuePair<string, string>> attrs, string selfClose)
        {
            StringBuilder sb = new StringBuilder("<").Append(tag);
            foreach (KeyValuePair<string, string> a in attrs)
            {
                sb.Append(' ').Append(a.Key);
                if (a.Value != null) sb.Append("=\"").Append(Esc(a.Value)).Append('"');
            }
            if (selfClose == "/") sb.Append(" /");
            return sb.Append('>').ToString();
        }

        static double Num(string v)
        {
            Match m = Regex.Match(v ?? "", @"^\s*(\d+(?:\.\d+)?)");
            double d;
            return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        static string Placeholder(string alt, string wv, string hv, bool remote, ref int blocked)
        {
            double w = Num(wv), h = Num(hv);
            if ((w > 0 && w <= 3) || (h > 0 && h <= 3)) { if (remote) blocked++; return ""; }   // 열람 확인용 1픽셀 그림
            if (remote) blocked++;
            alt = (alt ?? "").Trim();
            if (alt.Length > 60) alt = alt.Substring(0, 60);
            string text = "[" + (remote ? "외부 이미지" : "이미지 없음") + (alt.Length > 0 ? ": " + alt : "") + "]";
            string css = "display:inline-block;box-sizing:border-box;max-width:100%;border:1px dashed #a9b4be;color:#6b7884;background:#f6f8fa;font:12px/1.3 " + BaseFont + ";padding:2px 6px;margin:1px;vertical-align:middle;text-align:center"
                + (w > 0 ? ";width:" + w.ToString(CultureInfo.InvariantCulture) + "px" : "") + (h > 0 ? ";height:" + Math.Min(h, 400).ToString(CultureInfo.InvariantCulture) + "px" : "");
            return "<span style=\"" + Esc(css) + "\">" + Esc(text) + "</span>";
        }

        static string FromCid(string u, Dictionary<string, MailAttachment> cid)
        {
            string k = u.Substring(4).Trim();
            try { k = Uri.UnescapeDataString(k); } catch { }
            k = k.Trim('<', '>');
            MailAttachment a;
            if (!cid.TryGetValue(k, out a)) return null;
            a.Inline = true;
            string mime = a.Mime.StartsWith("image/") ? a.Mime : ImageMime(a.Name);
            return "data:" + mime + ";base64," + Convert.ToBase64String(a.Data);
        }

        static string ImageMime(string name)
        {
            switch (Path.GetExtension(name ?? "").ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".jfif": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".bmp": return "image/bmp";
                case ".webp": return "image/webp";
                default: return "image/png";
            }
        }

        static readonly Regex UrlRe = new Regex(@"url\(\s*(['""]?)(.*?)\1\s*\)", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public static string CleanCss(string css, Dictionary<string, MailAttachment> cid)
        {
            if (string.IsNullOrEmpty(css)) return "";
            css = Regex.Replace(css, @"@import[^;]*;?", "", RegexOptions.IgnoreCase);
            css = Regex.Replace(css, @"expression\s*\(", "x(", RegexOptions.IgnoreCase);
            css = Regex.Replace(css, @"behavior\s*:", "x-behavior:", RegexOptions.IgnoreCase);
            css = Regex.Replace(css, @"-moz-binding", "x-binding", RegexOptions.IgnoreCase);
            css = Regex.Replace(css, @"progid\s*:", "x-progid:", RegexOptions.IgnoreCase);
            css = Regex.Replace(css, @"position\s*:\s*fixed", "position:absolute", RegexOptions.IgnoreCase);
            css = UrlRe.Replace(css, delegate (Match m)
            {
                string u = m.Groups[2].Value.Trim();
                if (u.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)) { string v = FromCid(u, cid); return v != null ? "url(\"" + v + "\")" : "none"; }
                return u.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ? m.Value : "none";
            });
            return css;
        }
    }

    // 메일 → 본문 PDF(메일 옆) + 첨부('이메일첨부파일' 폴더) 저장 — PDF 듀얼뷰어와 같은 규칙
    static class MailSave
    {
        public const string AttDir = "이메일첨부파일";

        public class Result
        {
            public bool PathTooLong;   // 경로가 너무 길어 못 한 것이 있음
            public int Pdf, PdfSame, Att, AttSame, Mails, Simple;
            public string Diag;   // Edge로 못 만든 까닭 (간이 PDF로 대신했을 때)
            public List<string> Failed = new List<string>();
            public List<string> Folders = new List<string>();
            public string FirstPdf, FirstAttDir;
        }

        public static Result Run(string[] emls, bool pdf, bool att, Action<string> progress)
        {
            Result r = new Result();
            List<string> browsers = pdf ? HtmlPdf.FindBrowsers() : new List<string>();
            Dictionary<string, string> profiles = new Dictionary<string, string>();
            bool browserBroken = false;   // 한 번 다 실패하면 이번 묶음은 바로 간이 PDF로
            try
            {
                for (int i = 0; i < emls.Length; i++)
                {
                    string eml = emls[i];
                    string name = Path.GetFileName(eml);
                    if (progress != null) progress("메일 " + (i + 1) + "/" + emls.Length + " — " + name);
                    MailMessage m;
                    try { m = MailMessage.Load(eml); }
                    catch (Exception ex) { r.Failed.Add(name + ": 메일을 읽지 못함 (" + ex.Message + ")"); continue; }
                    r.Mails++;
                    string dir = Path.GetDirectoryName(eml);
                    if (!r.Folders.Contains(dir)) r.Folders.Add(dir);
                    if (pdf)
                    {
                        try
                        {
                            string hash = m.ContentHash();
                            string stem = Path.GetFileNameWithoutExtension(eml);
                            string baseName = Mime.CleanName(stem);
                            if (baseName.Length == 0) baseName = "메일";
                            string had = Reuse(dir, baseName, hash);
                            if (had == null)
                            {
                                // 1.3.2까지의 이름(180자 넘으면 뒤쪽만 남김)으로 만든 PDF도 찾음
                                string legacy = Mime.SafeFileName(stem);
                                if (legacy.Length > 0 && legacy != baseName) had = Reuse(dir, legacy, hash);
                            }
                            if (had != null) { r.PdfSame++; if (r.FirstPdf == null) r.FirstPdf = had; }
                            else
                            {
                                string target = UniqueNew(dir, baseName, ".pdf");
                                string diag = null;
                                bool ok = !browserBroken && HtmlPdf.Make(browsers, profiles, MailHtml.Build(m, true), target, hash, out diag);
                                if (!ok)
                                {
                                    if (!browserBroken) { browserBroken = true; r.Diag = diag; }
                                    SimplePdf.Make(m, target, hash);
                                    r.Simple++;
                                }
                                r.Pdf++;
                                if (r.FirstPdf == null) r.FirstPdf = target;
                            }
                        }
                        catch (PathTooLongException ex) { Program.Log(ex); r.PathTooLong = true; r.Failed.Add(name + ": 본문 PDF (" + LongPathText(dir, ex) + ")"); }
                        catch (Exception ex) { Program.Log(ex); r.Failed.Add(name + ": 본문 PDF (" + ex.Message + ")"); }
                    }
                    if (att)
                    {
                        List<MailAttachment> files = m.Files;
                        if (files.Count == 0) continue;
                        string ad = Path.Combine(dir, AttDir);
                        foreach (MailAttachment a in files)
                        {
                            try
                            {
                                if (ad.Length > 240) throw new PathTooLongException();
                                Directory.CreateDirectory(ad);
                                bool same;
                                SaveUnique(ad, a.Name, a.Data, out same);
                                if (same) r.AttSame++; else r.Att++;
                                if (r.FirstAttDir == null) r.FirstAttDir = ad;
                            }
                            catch (PathTooLongException ex) { Program.Log(ex); r.PathTooLong = true; r.Failed.Add(name + ": " + a.Name + " (" + LongPathText(ad, ex) + ")"); }
                            catch (Exception ex) { Program.Log(ex); r.Failed.Add(name + ": " + a.Name + " (" + ex.Message + ")"); }
                        }
                    }
                }
            }
            finally { foreach (string pr in profiles.Values) HtmlPdf.DeleteProfile(pr); }
            return r;
        }

        // ---------- 긴 경로 ----------
        // 윈도우·.NET은 '폴더 경로 + 파일 이름'이 260자를 넘으면 파일을 만들지 못함 (끝 문자 포함 → 259자까지)
        public const int MaxPath = 259;

        // dir 안에 '이름 + 붙임말 + 확장자'가 한도 안에 들도록 이름 뒤쪽을 자름 (앞의 날짜·보낸 사람은 남김)
        public static string FitName(string dir, string b, string suffix, string ext)
        {
            int room = MaxPath - (dir.TrimEnd('\\').Length + 1) - suffix.Length - ext.Length;
            if (room < 8) throw new PathTooLongException();
            if (b.Length <= room) return b;
            string t = b.Substring(0, room);
            if (t.Length > 0 && char.IsHighSurrogate(t[t.Length - 1])) t = t.Substring(0, t.Length - 1);
            t = t.TrimEnd(' ', '.', '_');
            return t.Length == 0 ? "file" : t;
        }

        // k번째 후보 경로: 1 → '이름.확장자', 2부터 → '이름 (k).확장자'
        public static string Candidate(string dir, string b, string ext, int k)
        {
            string suffix = k == 1 ? "" : " (" + k + ")";
            return Path.Combine(dir, FitName(dir, b, suffix, ext) + suffix + ext);
        }

        // 같은 폴더에 짧은 임시 이름으로 쓴 뒤 바꿈 (임시 이름 때문에 한도를 넘지 않게)
        public static Action<string> WriteHook;   // 시험용: 만들 파일 경로를 알려 줌

        public static void WriteFile(string target, byte[] data)
        {
            string dir = Path.GetDirectoryName(target);
            string tmp = Path.Combine(dir ?? "", "~qp" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            if (WriteHook != null) { WriteHook(target); if (!(dir == null || tmp.Length > MaxPath)) WriteHook(tmp); }
            if (dir == null || tmp.Length > MaxPath) { File.WriteAllBytes(target, data); return; }
            try
            {
                File.WriteAllBytes(tmp, data);
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        static string LongPathText(string dir, Exception ex)
        {
            return "경로가 너무 깁니다 — 이 폴더 경로가 " + (dir ?? "").Length + "자입니다. 폴더를 더 짧은 경로로 옮기거나 폴더 이름을 줄여 주세요";
        }

        // 이 메일로 전에 만든 본문 PDF(같은 파일 ID)가 있으면 그 파일
        static string Reuse(string dir, string baseName, string hash)
        {
            for (int k = 1; k <= 5; k++)
            {
                string p = Candidate(dir, baseName, ".pdf", k);
                if (!File.Exists(p)) break;
                try { if (HtmlPdf.PdfId(p) == hash) return p; } catch { }
            }
            return null;
        }

        static string UniqueNew(string dir, string baseName, string ext)
        {
            for (int k = 1; k < 1000; k++)
            {
                string p = Candidate(dir, baseName, ext, k);
                if (!File.Exists(p) && !Directory.Exists(p)) return p;
            }
            throw new IOException("같은 이름의 파일이 너무 많습니다");
        }

        // 같은 이름·같은 내용이면 그대로 두고, 내용이 다르면 ' (2)'를 붙여 새로 저장
        public static string SaveUnique(string dir, string name, byte[] data, out bool same)
        {
            if (name.Length == 0) name = "file.dat";
            string b = Path.GetFileNameWithoutExtension(name), e = Path.GetExtension(name);
            if (e.Length > 20) { b = name; e = ""; }
            for (int k = 1; k < 1000; k++)
            {
                string p = Candidate(dir, b, e, k);
                if (Directory.Exists(p)) continue;
                if (File.Exists(p))
                {
                    FileInfo fi = new FileInfo(p);
                    if (fi.Length == data.Length && SameBytes(p, data)) { same = true; return p; }
                    continue;
                }
                WriteFile(p, data);
                same = false;
                return p;
            }
            throw new IOException("같은 이름의 파일이 너무 많습니다");
        }

        static bool SameBytes(string path, byte[] data)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length != data.Length) return false;
            for (int i = 0; i < b.Length; i++) if (b[i] != data[i]) return false;
            return true;
        }

        public static string Summary(Result r)
        {
            List<string> parts = new List<string>();
            if (r.Pdf + r.PdfSame > 0) parts.Add("본문 PDF " + (r.Pdf + r.PdfSame) + "개" + (r.PdfSame > 0 ? " (" + r.PdfSame + "개는 이미 있음)" : "") + (r.Simple > 0 ? " (" + r.Simple + "개는 간이 PDF)" : ""));
            if (r.Att + r.AttSame > 0) parts.Add("첨부 " + (r.Att + r.AttSame) + "개 → '" + AttDir + "' 폴더" + (r.AttSame > 0 ? " (" + r.AttSame + "개는 이미 있음)" : ""));
            if (parts.Count == 0 && r.Failed.Count == 0) parts.Add("저장할 첨부가 없습니다");
            return string.Join(" · ", parts.ToArray());
        }
    }

    // Edge(없으면 Chrome)의 창 없는 모드로 HTML → PDF
    static class HtmlPdf
    {
        public static string FindBrowser()
        {
            List<string> l = FindBrowsers();
            return l.Count > 0 ? l[0] : null;
        }

        // Edge, Chrome 순서 (있는 것만)
        public static List<string> ForceBrowsers;   // 시험용

        public static List<string> FindBrowsers()
        {
            if (ForceBrowsers != null) return new List<string>(ForceBrowsers);
            List<string> found = new List<string>();
            foreach (string want in new string[] { "msedge.exe", "chrome.exe" })
            {
                string p = FindOne(want);
                if (p != null && !found.Exists(delegate (string x) { return string.Equals(x, p, StringComparison.OrdinalIgnoreCase); })) found.Add(p);
            }
            if (!Native.IsWindows && found.Count == 0) { string p = FindOne(""); if (p != null) found.Add(p); }
            return found;
        }

        static string FindOne(string only)
        {
            if (!Native.IsWindows)
            {
                foreach (string p in new string[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge" })
                    if (File.Exists(p)) return p;
                return null;
            }
            List<string> c = new List<string>();
            foreach (string exe in new string[] { only })
            {
                foreach (RegistryKey root in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser })
                {
                    try
                    {
                        using (RegistryKey k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                        {
                            string v = k == null ? null : k.GetValue("") as string;
                            if (!string.IsNullOrEmpty(v)) c.Add(v.Trim('"'));
                        }
                    }
                    catch { }
                }
                string pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? "", pf = Environment.GetEnvironmentVariable("ProgramFiles") ?? "";
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (exe == "msedge.exe")
                {
                    c.Add(Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"));
                    c.Add(Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
                }
                else
                {
                    c.Add(Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"));
                    c.Add(Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"));
                    c.Add(Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
                }
            }
            foreach (string p in c) { try { if (p.Length > 0 && File.Exists(p)) return p; } catch { } }
            return null;
        }

        public static string NewProfile()
        {
            string p = Path.Combine(Path.GetTempPath(), "QuadPane", "edge-" + Process.GetCurrentProcess().Id + "-" + Environment.TickCount);
            Directory.CreateDirectory(p);
            return p;
        }

        public static void DeleteProfile(string p)
        {
            for (int i = 0; i < 3; i++)
            {
                try { if (Directory.Exists(p)) Directory.Delete(p, true); return; }
                catch { System.Threading.Thread.Sleep(300); }
            }
        }

        // 성공한 (브라우저, 방식)을 기억해 다음 메일부터 먼저 씀
        static string goodBrowser, goodMode;
        static readonly string[] Modes = { "--headless", "--headless=old" };

        // 브라우저 여러 개·방식 여러 개를 차례로 시도. 실패하면 false와 원인(diag)
        public static bool Make(List<string> browsers, Dictionary<string, string> profiles, string html, string target, string id, out string diag)
        {
            diag = "";
            if (browsers.Count == 0) { diag = "Microsoft Edge·Chrome을 찾지 못함"; return false; }
            string work = Path.Combine(Path.GetTempPath(), "QuadPane", "mailpdf-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(work);
            string stamp = DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture);
            string htmlPath = Path.Combine(work, stamp + ".html"), pdfPath = Path.Combine(work, stamp + ".pdf");
            List<string[]> tries = new List<string[]>();
            if (goodBrowser != null && browsers.Contains(goodBrowser)) tries.Add(new string[] { goodBrowser, goodMode });
            foreach (string br in browsers) foreach (string md in Modes)
                    if (!(br == goodBrowser && md == goodMode && browsers.Contains(goodBrowser))) tries.Add(new string[] { br, md });
            StringBuilder why = new StringBuilder();
            try
            {
                File.WriteAllText(htmlPath, html, new UTF8Encoding(false));
                foreach (string[] t in tries)
                {
                    string prof;
                    if (!profiles.TryGetValue(t[0], out prof)) { prof = NewProfile(); profiles[t[0]] = prof; }
                    string d;
                    if (TryPrint(t[0], prof, t[1], htmlPath, pdfPath, out d))
                    {
                        byte[] b = File.ReadAllBytes(pdfPath);
                        b = StampId(b, id);
                        MailSave.WriteFile(target, b);
                        goodBrowser = t[0]; goodMode = t[1];
                        return true;
                    }
                    if (why.Length > 0) why.Append(" / ");
                    why.Append(Path.GetFileName(t[0])).Append(' ').Append(t[1]).Append(": ").Append(d);
                    try { File.Delete(pdfPath); } catch { }
                }
            }
            finally
            {
                try { File.Delete(htmlPath); } catch { }
                try { File.Delete(pdfPath); } catch { }
            }
            diag = why.ToString();
            return false;
        }

        static bool TryPrint(string browser, string profile, string mode, string htmlPath, string pdfPath, out string diag)
        {
            string url = new Uri(htmlPath).AbsoluteUri;
            StringBuilder a = new StringBuilder();
            a.Append(mode).Append(" --disable-gpu --no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-default-apps");
            a.Append(" --disable-background-networking --disable-component-update --mute-audio --enable-logging=stderr --log-level=2");
            if (!Native.IsWindows) a.Append(" --no-sandbox");
            a.Append(" --user-data-dir=").Append(Quote(profile));
            a.Append(" --no-pdf-header-footer --print-to-pdf-no-header");
            // 새 창 없는 모드는 출력 경로에 '\\'를 쓰면 파일을 만들지 않음 — '/'로 넘김
            a.Append(" --print-to-pdf=").Append(Quote(pdfPath.Replace('\\', '/')));
            a.Append(' ').Append(Quote(url));
            ProcessStartInfo psi = new ProcessStartInfo(browser, a.ToString());
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            StringBuilder log = new StringBuilder();
            DataReceivedEventHandler grab = delegate (object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                lock (log) { if (log.Length < 20000) log.Append(e.Data).Append('\n'); }
            };
            int code = -1;
            bool timeout = false;
            try
            {
                using (Process p = Process.Start(psi))
                {
                    p.ErrorDataReceived += grab;
                    p.OutputDataReceived += grab;
                    p.BeginErrorReadLine();
                    p.BeginOutputReadLine();
                    if (!p.WaitForExit(90000)) { timeout = true; try { p.Kill(); } catch { } }
                    else code = p.ExitCode;
                }
            }
            catch (Exception ex) { diag = "실행 못 함 (" + ex.Message + ")"; return false; }
            // 브라우저가 파일을 다 쓸 때까지 잠깐 기다림
            for (int i = 0; i < 40 && !(File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 0); i++) System.Threading.Thread.Sleep(150);
            if (File.Exists(pdfPath) && new FileInfo(pdfPath).Length >= 100)
            {
                byte[] head = new byte[4];
                using (FileStream fs = File.OpenRead(pdfPath)) fs.Read(head, 0, 4);
                if (head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F') { diag = ""; return true; }
                diag = "PDF가 아닌 파일이 만들어짐";
                return false;
            }
            string l;
            lock (log) l = log.ToString();
            // 로그에서 오류 줄만 골라 짧게
            List<string> keep = new List<string>();
            foreach (string line in l.Split('\n'))
            {
                string x = line.Trim();
                if (x.Length == 0) continue;
                if (x.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0 || x.IndexOf("FATAL", StringComparison.OrdinalIgnoreCase) >= 0 || x.IndexOf("pdf", StringComparison.OrdinalIgnoreCase) >= 0 || keep.Count == 0)
                    keep.Add(x.Length > 160 ? x.Substring(0, 160) + "…" : x);
            }
            if (keep.Count > 3) keep = keep.GetRange(keep.Count - 3, 3);
            diag = (timeout ? "90초 안에 끝나지 않음" : "끝남(코드 " + code + "), PDF 없음") + (keep.Count > 0 ? " — " + string.Join(" | ", keep.ToArray()) : "");
            Program.Log(new IOException("메일 PDF: " + Path.GetFileName(browser) + " " + mode + " → " + diag + "\n" + (l.Length > 4000 ? l.Substring(l.Length - 4000) : l)));
            return false;
        }

        static string Quote(string s) { return "\"" + s.Replace("\"", "\\\"") + "\""; }

        // 맨 끝 trailer에 /ID를 넣음 (교차 참조 표는 trailer 앞이라 위치가 바뀌지 않음)
        public static byte[] StampId(byte[] pdf, string id)
        {
            if (string.IsNullOrEmpty(id)) return pdf;
            Encoding l1 = Encoding.GetEncoding(28591);
            int tailStart = Math.Max(0, pdf.Length - 4096);
            string tail = l1.GetString(pdf, tailStart, pdf.Length - tailStart);
            int t = tail.LastIndexOf("trailer", StringComparison.Ordinal);
            int sx = tail.LastIndexOf("startxref", StringComparison.Ordinal);
            if (t < 0 || sx < t) return pdf;
            int open = tail.IndexOf("<<", t, StringComparison.Ordinal);
            int close = tail.LastIndexOf(">>", sx, StringComparison.Ordinal);
            if (open < 0 || close < open) return pdf;
            string dict = tail.Substring(open, close + 2 - open);
            string ids = "/ID [<" + id + "> <" + id + ">]";
            string nd = Regex.IsMatch(dict, @"/ID\s*\[")
                ? Regex.Replace(dict, @"/ID\s*\[[^\]]*\]", ids)
                : dict.Substring(0, dict.Length - 2) + "\n" + ids + ">>";
            string newTail = tail.Substring(0, open) + nd + tail.Substring(close + 2);
            byte[] nt = l1.GetBytes(newTail);
            byte[] res = new byte[tailStart + nt.Length];
            Buffer.BlockCopy(pdf, 0, res, 0, tailStart);
            Buffer.BlockCopy(nt, 0, res, tailStart, nt.Length);
            return res;
        }

        // PDF 듀얼뷰어와 같은 방식: 끝 64KB 안의 마지막 /ID 첫 값
        public static string PdfId(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long n = Math.Min(65536, fs.Length);
                fs.Seek(-n, SeekOrigin.End);
                byte[] b = new byte[n];
                int off = 0;
                while (off < n) { int k = fs.Read(b, off, (int)(n - off)); if (k <= 0) break; off += k; }
                string s = Encoding.GetEncoding(28591).GetString(b, 0, off);
                MatchCollection ms = Regex.Matches(s, @"/ID\s*\[\s*<([0-9A-Fa-f]+)>");
                return ms.Count > 0 ? ms[ms.Count - 1].Groups[1].Value.ToUpperInvariant() : "";
            }
        }
    }

    // Edge·Chrome으로 PDF를 못 만들 때: 머리 정보와 본문 글자·본문 그림을 A4 그림으로 그려 PDF로 (글자 검색은 안 됨)
    static class SimplePdf
    {
        const float Dpi = 150f;
        const int PW = 1240, PH = 1754, ML = 83, MR = 83, MT = 89, MB = 89;

        public static void Make(MailMessage m, string target, string id)
        {
            List<byte[]> pages = Render(m);
            byte[] pdf = Write(pages, m.Subject, id);
            MailSave.WriteFile(target, pdf);
        }

        class Ctx
        {
            public List<byte[]> Pages = new List<byte[]>();
            public System.Drawing.Bitmap Bmp;
            public System.Drawing.Graphics G;
            public float Y;
        }

        static void NewPage(Ctx c)
        {
            Flush(c);
            c.Bmp = new System.Drawing.Bitmap(PW, PH, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            c.Bmp.SetResolution(Dpi, Dpi);
            c.G = System.Drawing.Graphics.FromImage(c.Bmp);
            c.G.Clear(System.Drawing.Color.White);
            c.G.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            c.G.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            c.G.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            c.Y = MT;
        }

        static void Flush(Ctx c)
        {
            if (c.Bmp == null) return;
            c.G.Dispose();
            System.Drawing.Imaging.ImageCodecInfo jpg = null;
            foreach (System.Drawing.Imaging.ImageCodecInfo ci in System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()) if (ci.MimeType == "image/jpeg") jpg = ci;
            using (MemoryStream ms = new MemoryStream())
            {
                System.Drawing.Imaging.EncoderParameters ep = new System.Drawing.Imaging.EncoderParameters(1);
                ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                c.Bmp.Save(ms, jpg, ep);
                c.Pages.Add(ms.ToArray());
            }
            c.Bmp.Dispose();
            c.Bmp = null; c.G = null;
        }

        static void Need(Ctx c, float h)
        {
            if (c.Y + h > PH - MB && c.Y > MT + 1) NewPage(c);
        }

        static readonly System.Drawing.StringFormat Fmt = MakeFmt();
        static System.Drawing.StringFormat MakeFmt()
        {
            System.Drawing.StringFormat f = (System.Drawing.StringFormat)System.Drawing.StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= System.Drawing.StringFormatFlags.MeasureTrailingSpaces | System.Drawing.StringFormatFlags.NoWrap;
            return f;
        }

        static float W(System.Drawing.Graphics g, string s, System.Drawing.Font f)
        {
            return s.Length == 0 ? 0 : g.MeasureString(s, f, new System.Drawing.PointF(0, 0), Fmt).Width;
        }

        // 너비에 맞춰 줄 나누기 (빈칸에서 먼저, 안 되면 글자 단위)
        static List<string> Wrap(System.Drawing.Graphics g, string text, System.Drawing.Font f, float width)
        {
            List<string> lines = new List<string>();
            string rest = text.Replace("\t", "    ");
            if (rest.Length == 0) { lines.Add(""); return lines; }
            while (rest.Length > 0)
            {
                if (W(g, rest, f) <= width) { lines.Add(rest); break; }
                int lo = 1, hi = rest.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (W(g, rest.Substring(0, mid), f) <= width) lo = mid; else hi = mid - 1;
                }
                int cut = lo;
                int sp = rest.LastIndexOf(' ', Math.Max(0, cut - 1), Math.Max(1, cut));
                if (sp > cut / 3 && sp > 0) cut = sp + 1;
                lines.Add(rest.Substring(0, cut).TrimEnd());
                rest = rest.Substring(cut).TrimStart(' ');
            }
            return lines;
        }

        static void Text(Ctx c, string text, System.Drawing.Font f, System.Drawing.Color col, float x, float width, float lineGap)
        {
            float lh = f.GetHeight(c.G) * lineGap;
            using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(col))
                foreach (string line in Wrap(c.G, text, f, width))
                {
                    Need(c, lh);
                    c.G.DrawString(line, f, br, x, c.Y, Fmt);
                    c.Y += lh;
                }
        }

        static List<byte[]> Render(MailMessage m)
        {
            Ctx c = new Ctx();
            NewPage(c);
            string face = "Malgun Gothic";
            using (System.Drawing.Font title = new System.Drawing.Font(face, 15f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point))
            using (System.Drawing.Font label = new System.Drawing.Font(face, 9.5f, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point))
            using (System.Drawing.Font body = new System.Drawing.Font(face, 10.5f, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point))
            using (System.Drawing.Font note = new System.Drawing.Font(face, 8.5f, System.Drawing.FontStyle.Regular, System.Drawing.GraphicsUnit.Point))
            {
                float cw = PW - ML - MR;
                System.Drawing.Color ink = System.Drawing.Color.FromArgb(17, 17, 17), sub = System.Drawing.Color.FromArgb(91, 107, 120);
                Text(c, m.Subject.Length > 0 ? m.Subject : "(제목 없음)", title, ink, ML, cw, 1.15f);
                c.Y += 10;
                List<string> at = new List<string>();
                foreach (MailAttachment a in m.Files) at.Add(a.Name + " (" + Ui.Size(a.Data.Length) + ")");
                string[,] rows = { { "보낸 사람", m.From }, { "받는 사람", m.To }, { "참조", m.Cc }, { "날짜", m.DateText() }, { "첨부", string.Join(", ", at.ToArray()) } };
                float lw = 150;
                for (int i = 0; i < rows.GetLength(0); i++)
                {
                    if (string.IsNullOrEmpty(rows[i, 1])) continue;
                    float y0 = c.Y;
                    using (System.Drawing.SolidBrush br = new System.Drawing.SolidBrush(sub)) { Need(c, label.GetHeight(c.G)); y0 = c.Y; c.G.DrawString(rows[i, 0], label, br, ML, c.Y, Fmt); }
                    c.Y = y0;
                    Text(c, rows[i, 1], label, ink, ML + lw, cw - lw, 1.3f);
                }
                c.Y += 12;
                Need(c, 8);
                using (System.Drawing.SolidBrush line = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(31, 59, 77))) c.G.FillRectangle(line, ML, c.Y, cw, 4);
                c.Y += 30;

                // 본문: HTML은 글자와 본문 그림 순서대로
                List<MailAttachment> pics = new List<MailAttachment>();
                string text = BodyText(m, pics);
                foreach (string para in text.Split('\n'))
                {
                    int k = para.IndexOf('\u0001');
                    if (k >= 0)
                    {
                        int e = para.IndexOf('\u0001', k + 1);
                        int idx;
                        if (e > k && int.TryParse(para.Substring(k + 1, e - k - 1), out idx) && idx < pics.Count) { Picture(c, pics[idx], cw); continue; }
                    }
                    Text(c, para, body, ink, ML, cw, 1.45f);
                }
                c.Y += 20;
                Text(c, "※ Microsoft Edge로 PDF를 만들지 못해 4분할 탐색기가 간이 PDF로 저장했습니다 (글자 검색 안 됨).", note, sub, ML, cw, 1.3f);
            }
            Flush(c);
            return c.Pages;
        }

        static void Picture(Ctx c, MailAttachment a, float cw)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream(a.Data))
                using (System.Drawing.Image img = System.Drawing.Image.FromStream(ms))
                {
                    float w = img.Width * Dpi / 96f, h = img.Height * Dpi / 96f;
                    float maxH = PH - MT - MB;
                    float k = Math.Min(1f, Math.Min(cw / Math.Max(1f, w), maxH / Math.Max(1f, h)));
                    w *= k; h *= k;
                    Need(c, h + 8);
                    c.G.DrawImage(img, ML, c.Y, w, h);
                    c.Y += h + 8;
                }
            }
            catch { }
        }

        // HTML → 글자 (본문 그림은 \u0001번호\u0001 표시)
        static string BodyText(MailMessage m, List<MailAttachment> pics)
        {
            if (m.Html == null) return (m.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            string h = m.Html;
            try
            {
                TimeSpan to = TimeSpan.FromSeconds(4);
                RegexOptions o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
                h = Regex.Replace(h, @"<(style|script|head|title|noscript|xml)\b[^>]*>.*?</\1\s*>", "", o, to);
                h = Regex.Replace(h, @"<!--.*?-->", "", o, to);
                h = Regex.Replace(h, @"<img\b[^>]*>", delegate (Match im)
                {
                    Match src = Regex.Match(im.Value, @"src\s*=\s*[""']?cid:([^""'\s>]+)", RegexOptions.IgnoreCase);
                    if (!src.Success) return "";
                    string key = src.Groups[1].Value;
                    try { key = Uri.UnescapeDataString(key); } catch { }
                    key = key.Trim('<', '>');
                    foreach (MailAttachment a in m.Attachments)
                        if (a.ContentId.Length > 0 && string.Equals(a.ContentId, key, StringComparison.OrdinalIgnoreCase))
                        {
                            pics.Add(a);
                            return "\n\u0001" + (pics.Count - 1) + "\u0001\n";
                        }
                    return "";
                }, o, to);
                h = Regex.Replace(h, @"<li\b[^>]*>", "\n• ", o, to);
                h = Regex.Replace(h, @"<(br|hr)\b[^>]*>|</(p|div|tr|li|h[1-6]|table|blockquote|pre)\s*>", "\n", o, to);
                h = Regex.Replace(h, @"</t[dh]\s*>", "  ", o, to);
                h = Regex.Replace(h, @"<[^>]*>", "", o, to);
            }
            catch (RegexMatchTimeoutException) { h = Regex.Replace(m.Html, "<[^>]*>", " "); }
            h = System.Net.WebUtility.HtmlDecode(h).Replace("\r\n", "\n").Replace('\r', '\n').Replace(' ', ' ');
            StringBuilder sb = new StringBuilder();
            int blank = 0;
            foreach (string line0 in h.Split('\n'))
            {
                string line = Regex.Replace(line0, @"[ \t]+", " ").Trim();
                if (line.Length == 0) { if (++blank > 1) continue; }
                else blank = 0;
                sb.Append(line).Append('\n');
            }
            return sb.ToString().Trim('\n');
        }

        static byte[] Write(List<byte[]> pages, string title, string id)
        {
            MemoryStream ms = new MemoryStream();
            List<long> offs = new List<long>();
            Encoding l1 = Encoding.GetEncoding(28591);
            Action<string> put = delegate (string t) { byte[] b = l1.GetBytes(t); ms.Write(b, 0, b.Length); };
            put("%PDF-1.4\n%âãÏÓ\n");
            int n = pages.Count;
            int objs = 3 + n * 3;
            for (int i = 0; i <= objs; i++) offs.Add(0);
            offs[1] = ms.Position; put("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            StringBuilder kids = new StringBuilder();
            for (int i = 0; i < n; i++) kids.Append(4 + i * 3).Append(" 0 R ");
            offs[2] = ms.Position; put("2 0 obj\n<< /Type /Pages /Kids [" + kids + "] /Count " + n + " >>\nendobj\n");
            StringBuilder hex = new StringBuilder("FEFF");
            foreach (char ch in title ?? "") hex.Append(((int)ch).ToString("X4"));
            offs[3] = ms.Position; put("3 0 obj\n<< /Title <" + hex + "> /Producer (QuadPane) >>\nendobj\n");
            const string content = "q 595.28 0 0 841.89 0 0 cm /Im0 Do Q";
            for (int i = 0; i < n; i++)
            {
                int po = 4 + i * 3, co = po + 1, io = po + 2;
                offs[po] = ms.Position;
                put(po + " 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.28 841.89] /Resources << /XObject << /Im0 " + io + " 0 R >> >> /Contents " + co + " 0 R >>\nendobj\n");
                offs[co] = ms.Position;
                put(co + " 0 obj\n<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream\nendobj\n");
                offs[io] = ms.Position;
                put(io + " 0 obj\n<< /Type /XObject /Subtype /Image /Width " + PW + " /Height " + PH + " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + pages[i].Length + " >>\nstream\n");
                ms.Write(pages[i], 0, pages[i].Length);
                put("\nendstream\nendobj\n");
            }
            long xref = ms.Position;
            StringBuilder x = new StringBuilder();
            x.Append("xref\n0 ").Append(objs + 1).Append("\n0000000000 65535 f \n");
            for (int i = 1; i <= objs; i++) x.Append(offs[i].ToString("D10")).Append(" 00000 n \n");
            x.Append("trailer\n<< /Size ").Append(objs + 1).Append(" /Root 1 0 R /Info 3 0 R");
            if (!string.IsNullOrEmpty(id)) x.Append(" /ID [<").Append(id).Append("> <").Append(id).Append(">]");
            x.Append(" >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
            put(x.ToString());
            return ms.ToArray();
        }
    }
}
