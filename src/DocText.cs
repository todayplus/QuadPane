using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace QuadPane
{
    // 미리보기 처리기가 없을 때 문서 내용을 직접 읽어 보여주는 기능
    static class DocText
    {
        public class Result
        {
            public Image Image;      // 첫 쪽 미리보기 그림 (있으면)
            public string Text;      // 본문 글자
            public string Note;      // 안내 문구
        }

        public const int MaxChars = 400000;

        static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        public static byte[] ReadAll(string path, long limit)
        {
            using (FileStream fs = OpenShared(path))
            {
                long len = Math.Min(fs.Length, limit);
                byte[] b = new byte[len];
                int off = 0;
                while (off < len) { int n = fs.Read(b, off, (int)(len - off)); if (n <= 0) break; off += n; }
                if (off < len) Array.Resize(ref b, off);
                return b;
            }
        }

        static Image LoadImage(byte[] data)
        {
            if (data == null || data.Length == 0) return null;
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                using (Image img = Image.FromStream(ms))
                    return new Bitmap(img);
            }
            catch { return null; }
        }

        // ---------- 텍스트 인코딩 판별 (BOM → UTF-8 → CP949) ----------
        public static string Decode(byte[] b, bool truncated)
        {
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, (b.Length - 2) & ~1);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, (b.Length - 2) & ~1);
            UTF8Encoding strict = new UTF8Encoding(false, true);
            int cut = truncated ? 4 : 1;
            for (int t = 0; t < cut && t < b.Length; t++)
            {
                try { return strict.GetString(b, 0, b.Length - t); }
                catch (DecoderFallbackException) { }
            }
            try { return Encoding.GetEncoding(949).GetString(b); }
            catch { return Encoding.Default.GetString(b); }
        }

        // ---------- HWP 5.0 (복합 문서) ----------
        public static Result Hwp(string path) { return Hwp(path, true); }

        public static Result Hwp(string path, bool image)
        {
            Result r = new Result();
            byte[] data = ReadAll(path, 300L * 1024 * 1024);
            Cfb c = new Cfb(data);
            byte[] hdr = c.Read("FileHeader");
            if (hdr == null || hdr.Length < 40 || Encoding.ASCII.GetString(hdr, 0, 17) != "HWP Document File")
                throw new InvalidDataException("HWP 5.0 형식이 아닙니다");
            uint props = BitConverter.ToUInt32(hdr, 36);
            bool compressed = (props & 1) != 0, password = (props & 2) != 0, dist = (props & 4) != 0;
            if (image) r.Image = LoadImage(c.Read("PrvImage"));
            StringBuilder sb = new StringBuilder();
            if (!password && !dist)
            {
                List<Cfb.Entry> secs = c.Children("BodyText");
                secs.Sort(delegate (Cfb.Entry a, Cfb.Entry b) { return SecNo(a.Name).CompareTo(SecNo(b.Name)); });
                foreach (Cfb.Entry e in secs)
                {
                    if (!e.Name.StartsWith("Section")) continue;
                    byte[] raw = c.Read(e);
                    if (raw == null) continue;
                    if (compressed) raw = Inflate(raw, 64L * 1024 * 1024);
                    HwpRecords(raw, sb);
                    if (sb.Length > MaxChars) break;
                }
            }
            if (sb.ToString().Trim().Length == 0)
            {
                sb.Length = 0;
                byte[] pt = c.Read("PrvText");
                if (pt != null) sb.Append(Encoding.Unicode.GetString(pt, 0, pt.Length & ~1));
                if (password) r.Note = "암호가 걸린 문서라 문서에 저장된 앞부분만 보여줍니다.";
                else if (dist) r.Note = "배포용 문서라 문서에 저장된 앞부분만 보여줍니다.";
            }
            r.Text = Tidy(sb.ToString());
            return r;
        }

        static int SecNo(string name)
        {
            int n;
            return int.TryParse(name.Substring(Math.Min(7, name.Length)), out n) ? n : 9999;
        }

        static byte[] Inflate(byte[] raw, long limit)
        {
            using (MemoryStream src = new MemoryStream(raw))
            using (DeflateStream ds = new DeflateStream(src, CompressionMode.Decompress))
            using (MemoryStream dst = new MemoryStream())
            {
                byte[] buf = new byte[65536];
                int n;
                try
                {
                    while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, n);
                        if (dst.Length > limit) break;
                    }
                }
                catch (InvalidDataException) { }
                return dst.ToArray();
            }
        }

        // 문단 글자 레코드(HWPTAG_PARA_TEXT = 67)만 모음
        static void HwpRecords(byte[] d, StringBuilder sb)
        {
            int pos = 0;
            while (pos + 4 <= d.Length)
            {
                uint h = BitConverter.ToUInt32(d, pos); pos += 4;
                int tag = (int)(h & 0x3FF);
                int size = (int)((h >> 20) & 0xFFF);
                if (size == 0xFFF)
                {
                    if (pos + 4 > d.Length) break;
                    size = (int)BitConverter.ToUInt32(d, pos); pos += 4;
                }
                if (size < 0 || pos + size > d.Length) break;
                if (tag == 67) ParaText(d, pos, size, sb);
                pos += size;
                if (sb.Length > MaxChars) break;
            }
        }

        static void ParaText(byte[] d, int pos, int size, StringBuilder sb)
        {
            int end = pos + size, i = pos;
            while (i + 1 < end)
            {
                int ch = d[i] | (d[i + 1] << 8);
                if (ch >= 32) { sb.Append((char)ch); i += 2; continue; }
                switch (ch)
                {
                    case 9: sb.Append('\t'); i += 16; break;           // 탭 (인라인 컨트롤)
                    case 10: sb.Append('\n'); i += 2; break;           // 줄 바꿈
                    case 24: sb.Append('-'); i += 2; break;            // 하이픈
                    case 30: case 31: sb.Append(' '); i += 2; break;   // 묶음·고정폭 빈칸
                    default:
                        if (ch == 0 || ch == 13 || (ch >= 25 && ch <= 29)) i += 2;  // 문자 컨트롤
                        else i += 16;                                              // 인라인·확장 컨트롤(8글자 크기)
                        break;
                }
            }
            sb.Append('\n');
        }

        static string Tidy(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = s.Replace("\r\n", "\n");
            s = Regex.Replace(s, "\n{3,}", "\n\n");
            if (s.Length > MaxChars) s = s.Substring(0, MaxChars) + "\n\n… (앞부분만 표시)";
            return s.Replace("\n", "\r\n").Trim();
        }

        // ---------- HWPX · DOCX · PPTX · XLSX (ZIP + XML) ----------
        public static Result Zipped(string path) { return Zipped(path, true); }

        public static Result Zipped(string path, bool image)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            Result r = new Result();
            using (FileStream fs = OpenShared(path))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                StringBuilder sb = new StringBuilder();
                if (ext == ".hwpx" || ext == ".hwtx")
                {
                    if (image) r.Image = LoadImage(EntryBytes(z, "Preview/PrvImage.png"));
                    foreach (ZipArchiveEntry e in Numbered(z, @"^Contents/section(\d+)\.xml$")) XmlText(e, sb);
                    if (sb.Length == 0)
                    {
                        byte[] pt = EntryBytes(z, "Preview/PrvText.txt");
                        if (pt != null) sb.Append(Decode(pt, false));
                    }
                }
                else if (ext.StartsWith(".ppt") || ext.StartsWith(".pot"))
                {
                    int n = 1;
                    foreach (ZipArchiveEntry e in Numbered(z, @"^ppt/slides/slide(\d+)\.xml$"))
                    {
                        sb.Append("──── 슬라이드 ").Append(n++).Append(" ────\n");
                        XmlText(e, sb);
                        sb.Append('\n');
                    }
                }
                else if (ext.StartsWith(".xls"))
                {
                    XlsxText(z, sb);
                    r.Note = "엑셀 시트의 값을 칸마다 탭으로 나눠 보여줍니다 (서식·수식은 빼고).";
                }
                else
                {
                    ZipArchiveEntry e = z.GetEntry("word/document.xml");
                    if (e != null) XmlText(e, sb);
                }
                if (image && r.Image == null)
                {
                    foreach (string t in new string[] { "docProps/thumbnail.jpeg", "docProps/thumbnail.jpg", "docProps/thumbnail.png", "docProps/thumbnail.emf", "docProps/thumbnail.wmf" })
                    {
                        r.Image = LoadImage(EntryBytes(z, t));
                        if (r.Image != null) break;
                    }
                }
                r.Text = Tidy(sb.ToString());
            }
            return r;
        }

        static byte[] EntryBytes(ZipArchive z, string name)
        {
            ZipArchiveEntry e = z.GetEntry(name);
            if (e == null || e.Length > 64L * 1024 * 1024) return null;
            using (Stream s = e.Open())
            using (MemoryStream ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        static List<ZipArchiveEntry> Numbered(ZipArchive z, string pattern)
        {
            List<KeyValuePair<int, ZipArchiveEntry>> l = new List<KeyValuePair<int, ZipArchiveEntry>>();
            Regex re = new Regex(pattern, RegexOptions.IgnoreCase);
            foreach (ZipArchiveEntry e in z.Entries)
            {
                Match m = re.Match(e.FullName);
                if (m.Success) l.Add(new KeyValuePair<int, ZipArchiveEntry>(int.Parse(m.Groups[1].Value), e));
            }
            l.Sort(delegate (KeyValuePair<int, ZipArchiveEntry> a, KeyValuePair<int, ZipArchiveEntry> b) { return a.Key.CompareTo(b.Key); });
            List<ZipArchiveEntry> res = new List<ZipArchiveEntry>();
            foreach (KeyValuePair<int, ZipArchiveEntry> kv in l) res.Add(kv.Value);
            return res;
        }

        // <t> 요소의 글자를 모으고 <p>(문단)·<si>가 끝나면 줄을 바꿈
        static void XmlText(ZipArchiveEntry e, StringBuilder sb)
        {
            XmlReaderSettings xs = new XmlReaderSettings();
            xs.DtdProcessing = DtdProcessing.Ignore;
            xs.XmlResolver = null;
            using (Stream s = e.Open())
            using (XmlReader r = XmlReader.Create(s, xs))
            {
                int inT = 0;
                while (r.Read())
                {
                    switch (r.NodeType)
                    {
                        case XmlNodeType.Element:
                            {
                                string n = r.LocalName;
                                if (n == "t") { if (!r.IsEmptyElement) inT++; }
                                else if (n == "tab") sb.Append('\t');
                                else if (n == "br" || n == "lineBreak" || n == "cr") sb.Append('\n');
                                break;
                            }
                        case XmlNodeType.EndElement:
                            {
                                string n = r.LocalName;
                                if (n == "t") { if (inT > 0) inT--; }
                                else if (n == "p" || n == "si") sb.Append('\n');
                                break;
                            }
                        case XmlNodeType.Text:
                        case XmlNodeType.CDATA:
                        case XmlNodeType.Whitespace:
                        case XmlNodeType.SignificantWhitespace:
                            if (inT > 0) sb.Append(r.Value);
                            break;
                    }
                    if (sb.Length > MaxChars) return;
                }
            }
        }

        // 엑셀: 시트마다 행을 한 줄로, 칸은 탭으로
        static void XlsxText(ZipArchive z, StringBuilder sb)
        {
            XmlReaderSettings xs = new XmlReaderSettings();
            xs.DtdProcessing = DtdProcessing.Ignore;
            xs.XmlResolver = null;
            List<string> shared = new List<string>();
            ZipArchiveEntry ss = z.GetEntry("xl/sharedStrings.xml");
            if (ss != null)
            {
                using (Stream s = ss.Open())
                using (XmlReader r = XmlReader.Create(s, xs))
                {
                    StringBuilder cur = null; int inT = 0;
                    while (r.Read())
                    {
                        if (r.NodeType == XmlNodeType.Element)
                        {
                            if (r.LocalName == "si") cur = new StringBuilder();
                            else if (r.LocalName == "t" && !r.IsEmptyElement) inT++;
                            else if (r.LocalName == "rPh" && !r.IsEmptyElement) inT -= 1000;   // 읽는 법(후리가나) 제외
                        }
                        else if (r.NodeType == XmlNodeType.EndElement)
                        {
                            if (r.LocalName == "si") { shared.Add(cur == null ? "" : cur.ToString()); cur = null; }
                            else if (r.LocalName == "t") inT--;
                            else if (r.LocalName == "rPh") inT += 1000;
                        }
                        else if ((r.NodeType == XmlNodeType.Text || r.NodeType == XmlNodeType.SignificantWhitespace || r.NodeType == XmlNodeType.Whitespace) && inT > 0 && cur != null)
                            cur.Append(r.Value);
                    }
                }
            }
            List<string> names = new List<string>();
            ZipArchiveEntry wb = z.GetEntry("xl/workbook.xml");
            if (wb != null)
            {
                using (Stream s = wb.Open())
                using (XmlReader r = XmlReader.Create(s, xs))
                    while (r.Read()) if (r.NodeType == XmlNodeType.Element && r.LocalName == "sheet") names.Add(r.GetAttribute("name"));
            }
            int n = 0;
            foreach (ZipArchiveEntry e in Numbered(z, @"^xl/worksheets/sheet(\d+)\.xml$"))
            {
                string title = n < names.Count && !string.IsNullOrEmpty(names[n]) ? names[n] : "시트 " + (n + 1);
                n++;
                sb.Append("──── ").Append(title).Append(" ────\n");
                int rows = 0;
                using (Stream s = e.Open())
                using (XmlReader r = XmlReader.Create(s, xs))
                {
                    List<string> cells = null; string type = null; int col = 0; StringBuilder val = null; bool inV = false, inT = false;
                    while (r.Read())
                    {
                        if (r.NodeType == XmlNodeType.Element)
                        {
                            switch (r.LocalName)
                            {
                                case "row": cells = new List<string>(); break;
                                case "c":
                                    type = r.GetAttribute("t");
                                    col = ColIndex(r.GetAttribute("r"), cells == null ? 0 : cells.Count);
                                    val = new StringBuilder();
                                    if (r.IsEmptyElement) val = null;
                                    break;
                                case "v": inV = !r.IsEmptyElement; break;
                                case "t": inT = !r.IsEmptyElement; break;
                            }
                        }
                        else if (r.NodeType == XmlNodeType.EndElement)
                        {
                            switch (r.LocalName)
                            {
                                case "v": inV = false; break;
                                case "t": inT = false; break;
                                case "c":
                                    if (cells != null && val != null)
                                    {
                                        string v = val.ToString();
                                        int si;
                                        if (type == "s" && int.TryParse(v, out si) && si >= 0 && si < shared.Count) v = shared[si];
                                        else if (type == "b") v = v == "1" ? "TRUE" : "FALSE";
                                        while (cells.Count < col) cells.Add("");
                                        if (cells.Count == col) cells.Add(v); else cells[col] = v;
                                    }
                                    val = null;
                                    break;
                                case "row":
                                    if (cells != null)
                                    {
                                        sb.Append(string.Join("\t", cells.ToArray()).Replace("\n", " ")).Append('\n');
                                        rows++;
                                    }
                                    cells = null;
                                    break;
                            }
                        }
                        else if ((r.NodeType == XmlNodeType.Text || r.NodeType == XmlNodeType.Whitespace || r.NodeType == XmlNodeType.SignificantWhitespace) && val != null && (inV || inT))
                            val.Append(r.Value);
                        if (rows >= 3000 || sb.Length > MaxChars) { sb.Append("… (앞부분만 표시)\n"); break; }
                    }
                }
                sb.Append('\n');
                if (sb.Length > MaxChars) break;
            }
        }

        static int ColIndex(string cellRef, int fallback)
        {
            if (string.IsNullOrEmpty(cellRef)) return fallback;
            int c = 0, i = 0;
            while (i < cellRef.Length && char.IsLetter(cellRef[i])) { c = c * 26 + (char.ToUpperInvariant(cellRef[i]) - 'A' + 1); i++; }
            return c > 0 ? Math.Min(c - 1, 1000) : fallback;
        }

        // ---------- ZIP 목록 ----------
        public static string ZipList(string path)
        {
            StringBuilder sb = new StringBuilder();
            using (FileStream fs = OpenShared(path))
            using (ZipArchive z = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                int files = 0; long total = 0; int shown = 0;
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    bool dir = e.FullName.EndsWith("/");
                    if (!dir) { files++; total += e.Length; }
                    if (shown < 3000)
                    {
                        sb.Append(dir ? "[폴더] " : "").Append(e.FullName);
                        if (!dir) sb.Append("    ").Append(Ui.Size(e.Length));
                        sb.Append("\r\n");
                        shown++;
                    }
                }
                sb.Insert(0, "파일 " + files + "개, 압축을 풀면 " + Ui.Size(total) + "\r\n\r\n");
            }
            return sb.ToString();
        }
    }

    // 복합 문서(OLE Compound File) 읽기 — HWP 5.0 파일 구조
    class Cfb
    {
        public class Entry
        {
            public string Name; public int Type; public int Left, Right, Child; public uint Start; public long Size;
        }

        const uint EndOfChain = 0xFFFFFFFA;
        readonly byte[] d;
        readonly int secSize, miniSize;
        readonly uint miniCutoff;
        readonly List<uint> fat = new List<uint>();
        readonly List<uint> miniFat = new List<uint>();
        readonly List<Entry> dirs = new List<Entry>();
        readonly byte[] miniStream;

        public Cfb(byte[] data)
        {
            d = data;
            if (d.Length < 512 || BitConverter.ToUInt64(d, 0) != 0xE11AB1A1E011CFD0UL) throw new InvalidDataException("복합 문서 형식이 아닙니다");
            secSize = 1 << BitConverter.ToUInt16(d, 0x1E);
            miniSize = 1 << BitConverter.ToUInt16(d, 0x20);
            if (secSize < 128 || secSize > 65536) throw new InvalidDataException("잘못된 섹터 크기");
            uint firstDir = U32(0x30);
            miniCutoff = U32(0x38);
            uint firstMiniFat = U32(0x3C);
            uint firstDifat = U32(0x44);

            List<uint> fatSecs = new List<uint>();
            for (int i = 0; i < 109; i++) { uint s = U32(0x4C + i * 4); if (s < EndOfChain) fatSecs.Add(s); }
            uint ds = firstDifat; int guard = 0;
            while (ds < EndOfChain && guard++ < 100000)
            {
                long off = Off(ds);
                if (off + secSize > d.Length) break;
                int per = secSize / 4 - 1;
                for (int i = 0; i < per; i++) { uint s = U32((int)off + i * 4); if (s < EndOfChain) fatSecs.Add(s); }
                ds = U32((int)off + per * 4);
            }
            foreach (uint fs in fatSecs)
            {
                long off = Off(fs);
                if (off + secSize > d.Length) break;
                for (int i = 0; i < secSize / 4; i++) fat.Add(U32((int)off + i * 4));
            }
            byte[] dir = Chain(firstDir, -1);
            for (int i = 0; i + 128 <= dir.Length; i += 128)
            {
                Entry e = new Entry();
                int nl = BitConverter.ToUInt16(dir, i + 0x40);
                e.Name = nl >= 2 && nl <= 64 ? Encoding.Unicode.GetString(dir, i, nl - 2) : "";
                e.Type = dir[i + 0x42];
                e.Left = BitConverter.ToInt32(dir, i + 0x44);
                e.Right = BitConverter.ToInt32(dir, i + 0x48);
                e.Child = BitConverter.ToInt32(dir, i + 0x4C);
                e.Start = BitConverter.ToUInt32(dir, i + 0x74);
                e.Size = secSize == 512 ? BitConverter.ToUInt32(dir, i + 0x78) : BitConverter.ToInt64(dir, i + 0x78);
                dirs.Add(e);
            }
            if (dirs.Count == 0) throw new InvalidDataException("디렉터리가 없습니다");
            if (firstMiniFat < EndOfChain)
            {
                byte[] mf = Chain(firstMiniFat, -1);
                for (int i = 0; i + 4 <= mf.Length; i += 4) miniFat.Add(BitConverter.ToUInt32(mf, i));
            }
            miniStream = Chain(dirs[0].Start, dirs[0].Size);
        }

        uint U32(int off) { return off + 4 <= d.Length ? BitConverter.ToUInt32(d, off) : EndOfChain; }
        long Off(uint sec) { return ((long)sec + 1) * secSize; }

        byte[] Chain(uint start, long size)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                uint s = start; int guard = 0;
                while (s < EndOfChain && guard++ <= fat.Count)
                {
                    long off = Off(s);
                    if (off >= d.Length) break;
                    ms.Write(d, (int)off, (int)Math.Min(secSize, d.Length - off));
                    if (size >= 0 && ms.Length >= size) break;
                    if (s >= fat.Count) break;
                    s = fat[(int)s];
                }
                byte[] r = ms.ToArray();
                if (size >= 0 && r.Length > size) Array.Resize(ref r, (int)size);
                return r;
            }
        }

        byte[] MiniChain(uint start, long size)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                uint s = start; int guard = 0;
                while (s < EndOfChain && guard++ <= miniFat.Count)
                {
                    long off = (long)s * miniSize;
                    if (off >= miniStream.Length) break;
                    ms.Write(miniStream, (int)off, (int)Math.Min(miniSize, miniStream.Length - off));
                    if (ms.Length >= size) break;
                    if (s >= miniFat.Count) break;
                    s = miniFat[(int)s];
                }
                byte[] r = ms.ToArray();
                if (r.Length > size) Array.Resize(ref r, (int)size);
                return r;
            }
        }

        public byte[] Read(Entry e)
        {
            if (e == null || e.Type != 2) return null;
            if (e.Size < miniCutoff) return MiniChain(e.Start, e.Size);
            return Chain(e.Start, e.Size);
        }

        public byte[] Read(string name)
        {
            foreach (Entry e in Children(0)) if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return Read(e);
            return null;
        }

        public List<Entry> Children(string storage)
        {
            List<Entry> root = Children(0);
            foreach (Entry e in root)
                if (e.Type == 1 && string.Equals(e.Name, storage, StringComparison.OrdinalIgnoreCase)) return Children(dirs.IndexOf(e));
            return new List<Entry>();
        }

        public List<Entry> Children(int index)
        {
            List<Entry> res = new List<Entry>();
            if (index < 0 || index >= dirs.Count) return res;
            Stack<int> st = new Stack<int>();
            HashSet<int> seen = new HashSet<int>();
            st.Push(dirs[index].Child);
            while (st.Count > 0)
            {
                int i = st.Pop();
                if (i < 0 || i >= dirs.Count || !seen.Add(i)) continue;
                Entry e = dirs[i];
                res.Add(e);
                st.Push(e.Left);
                st.Push(e.Right);
            }
            return res;
        }
    }
}
