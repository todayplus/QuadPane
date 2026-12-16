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
            StringBuilder sb = new StringBuilder();
            foreach (char c in n ?? "")
            {
                if (c < 32 || c == 127 || c == '‎' || c == '‏' || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩')) continue;
                sb.Append("\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c);
            }
            string s = sb.ToString().Trim().Trim('.').Trim();
            if (s.Length > 180) s = s.Substring(s.Length - 180);
            return s;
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
            public int Pdf, PdfSame, Att, AttSame, Mails;
            public List<string> Failed = new List<string>();
            public List<string> Folders = new List<string>();
            public string FirstPdf, FirstAttDir;
        }

        public static Result Run(string[] emls, bool pdf, bool att, Action<string> progress)
        {
            Result r = new Result();
            string browser = pdf ? HtmlPdf.FindBrowser() : null;
            if (pdf && browser == null) r.Failed.Add("PDF를 만들 Microsoft Edge(또는 Chrome)를 찾지 못했습니다");
            string profile = null;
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
                    if (pdf && browser != null)
                    {
                        try
                        {
                            string hash = m.ContentHash();
                            string baseName = Mime.SafeFileName(Path.GetFileNameWithoutExtension(eml));
                            if (baseName.Length == 0) baseName = "메일";
                            string had = Reuse(dir, baseName, hash);
                            if (had != null) { r.PdfSame++; if (r.FirstPdf == null) r.FirstPdf = had; }
                            else
                            {
                                if (profile == null) profile = HtmlPdf.NewProfile();
                                string target = UniqueNew(dir, baseName + ".pdf");
                                HtmlPdf.Make(browser, profile, MailHtml.Build(m, true), target, hash);
                                r.Pdf++;
                                if (r.FirstPdf == null) r.FirstPdf = target;
                            }
                        }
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
                                Directory.CreateDirectory(ad);
                                bool same;
                                SaveUnique(ad, a.Name, a.Data, out same);
                                if (same) r.AttSame++; else r.Att++;
                                if (r.FirstAttDir == null) r.FirstAttDir = ad;
                            }
                            catch (Exception ex) { Program.Log(ex); r.Failed.Add(name + ": " + a.Name + " (" + ex.Message + ")"); }
                        }
                    }
                }
            }
            finally { if (profile != null) HtmlPdf.DeleteProfile(profile); }
            return r;
        }

        // 이 메일로 전에 만든 본문 PDF(같은 파일 ID)가 있으면 그 파일
        static string Reuse(string dir, string baseName, string hash)
        {
            for (int k = 1; k <= 5; k++)
            {
                string p = Path.Combine(dir, k == 1 ? baseName + ".pdf" : baseName + " (" + k + ").pdf");
                if (!File.Exists(p)) break;
                try { if (HtmlPdf.PdfId(p) == hash) return p; } catch { }
            }
            return null;
        }

        static string UniqueNew(string dir, string name)
        {
            string b = Path.GetFileNameWithoutExtension(name), e = Path.GetExtension(name);
            for (int k = 1; k < 1000; k++)
            {
                string p = Path.Combine(dir, k == 1 ? name : b + " (" + k + ")" + e);
                if (!File.Exists(p) && !Directory.Exists(p)) return p;
            }
            throw new IOException("같은 이름의 파일이 너무 많습니다");
        }

        // 같은 이름·같은 내용이면 그대로 두고, 내용이 다르면 ' (2)'를 붙여 새로 저장
        public static string SaveUnique(string dir, string name, byte[] data, out bool same)
        {
            if (name.Length == 0) name = "file.dat";
            string b = Path.GetFileNameWithoutExtension(name), e = Path.GetExtension(name);
            for (int k = 1; k < 1000; k++)
            {
                string p = Path.Combine(dir, k == 1 ? name : b + " (" + k + ")" + e);
                if (Directory.Exists(p)) continue;
                if (File.Exists(p))
                {
                    FileInfo fi = new FileInfo(p);
                    if (fi.Length == data.Length && SameBytes(p, data)) { same = true; return p; }
                    continue;
                }
                string tmp = p + ".qptmp";
                File.WriteAllBytes(tmp, data);
                File.Move(tmp, p);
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
            if (r.Pdf + r.PdfSame > 0) parts.Add("본문 PDF " + (r.Pdf + r.PdfSame) + "개" + (r.PdfSame > 0 ? " (" + r.PdfSame + "개는 이미 있음)" : ""));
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
            if (!Native.IsWindows)
            {
                foreach (string p in new string[] { "/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge" })
                    if (File.Exists(p)) return p;
                return null;
            }
            List<string> c = new List<string>();
            foreach (string exe in new string[] { "msedge.exe", "chrome.exe" })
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

        public static void Make(string browser, string profile, string html, string target, string id)
        {
            string work = Path.Combine(Path.GetTempPath(), "QuadPane", "mailpdf-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(work);
            string stamp = DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture);
            string htmlPath = Path.Combine(work, stamp + ".html"), pdfPath = Path.Combine(work, stamp + ".pdf");
            try
            {
                File.WriteAllText(htmlPath, html, new UTF8Encoding(false));
                string url = new Uri(htmlPath).AbsoluteUri;
                StringBuilder a = new StringBuilder();
                a.Append("--headless --disable-gpu --no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-default-apps");
                a.Append(" --disable-background-networking --disable-component-update --mute-audio");
                if (!Native.IsWindows) a.Append(" --no-sandbox");
                a.Append(" --user-data-dir=").Append(Quote(profile));
                a.Append(" --no-pdf-header-footer --print-to-pdf-no-header");
                a.Append(" --print-to-pdf=").Append(Quote(pdfPath));
                a.Append(' ').Append(Quote(url));
                ProcessStartInfo psi = new ProcessStartInfo(browser, a.ToString());
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardError = false;
                psi.RedirectStandardOutput = false;
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(90000))
                    {
                        try { p.Kill(); } catch { }
                        throw new TimeoutException("PDF 만들기가 90초 안에 끝나지 않았습니다");
                    }
                }
                // 브라우저가 파일을 다 쓸 때까지 잠깐 기다림
                for (int i = 0; i < 20 && !(File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 0); i++) System.Threading.Thread.Sleep(150);
                if (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length < 100) throw new IOException("브라우저가 PDF를 만들지 못했습니다");
                byte[] b = File.ReadAllBytes(pdfPath);
                if (b.Length < 5 || b[0] != '%' || b[1] != 'P' || b[2] != 'D' || b[3] != 'F') throw new IOException("만들어진 파일이 PDF가 아닙니다");
                b = StampId(b, id);
                string tmp = target + ".qptmp";
                File.WriteAllBytes(tmp, b);
                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target);
            }
            finally
            {
                try { File.Delete(htmlPath); } catch { }
                try { File.Delete(pdfPath); } catch { }
            }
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
}
