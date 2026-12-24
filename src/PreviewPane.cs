using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace QuadPane
{
    // 파일 작업 전에 해당 파일을 잡고 있는 미리보기를 닫기 위한 목록
    static class PreviewRegistry
    {
        static readonly List<PreviewPane> panes = new List<PreviewPane>();
        public static void Add(PreviewPane p) { lock (panes) panes.Add(p); }
        public static void Remove(PreviewPane p) { lock (panes) panes.Remove(p); }

        public static void ReleaseAll(string[] paths)
        {
            if (paths == null) return;
            PreviewPane[] arr;
            lock (panes) arr = panes.ToArray();
            foreach (PreviewPane p in arr)
            {
                try
                {
                    if (p.InvokeRequired) p.Invoke((MethodInvoker)delegate { p.ReleaseIfAffected(paths); });
                    else p.ReleaseIfAffected(paths);
                }
                catch { }
            }
        }
    }

    // 탭마다 오른쪽에 붙는 미리보기 창
    class PreviewPane : UserControl
    {
        static readonly HashSet<string> ImageExts = Set(".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".ico");
        static readonly HashSet<string> TextExts = Set(".txt", ".log", ".md", ".markdown", ".csv", ".tsv", ".ini", ".cfg", ".conf", ".config", ".inf", ".json", ".xml", ".xaml",
            ".yml", ".yaml", ".toml", ".cs", ".vb", ".py", ".js", ".ts", ".jsx", ".tsx", ".java", ".kt", ".c", ".cpp", ".cc", ".h", ".hpp", ".go", ".rs", ".rb", ".php",
            ".pl", ".lua", ".swift", ".m", ".r", ".sql", ".css", ".scss", ".less", ".bat", ".cmd", ".ps1", ".psm1", ".sh", ".vbs", ".reg", ".gitignore", ".gitattributes",
            ".editorconfig", ".properties", ".srt", ".smi", ".vtt", ".tex", ".bib", ".nfo", ".diz", ".asm", ".csproj", ".sln", ".props", ".manifest", ".env", ".lst", ".url");
        static readonly HashSet<string> ZipDocExts = Set(".hwpx", ".hwtx", ".docx", ".docm", ".dotx", ".dotm", ".pptx", ".pptm", ".ppsx", ".potx", ".xlsx", ".xlsm", ".xltx");
        static readonly HashSet<string> SourceAsText = Set(".htm", ".html", ".xhtml", ".svg", ".eml", ".mht", ".mhtml");

        static HashSet<string> Set(params string[] a) { return new HashSet<string>(a, StringComparer.OrdinalIgnoreCase); }

        readonly Panel header, body;
        readonly PictureBox icon;
        readonly Label lblName, lblInfo;
        readonly IconButton btnOpen, btnPrev, btnNext, btnFit, btnMore;
        readonly Panel htmlPanel;
        readonly Label htmlNote;
        HtmlView html;
        static bool htmlBroken;
        string mode = "", lastError;
        readonly ImageView image;
        readonly PdfView pdf;
        string handlerOnce;   // 이 파일만 윈도우 처리기로 (PDF 오른쪽 메뉴)
        readonly RichTextBox text;
        readonly PreviewHandlerHost host;
        readonly Panel fallback;
        readonly PictureBox fbPic;
        readonly RichTextBox fbText;
        readonly Label fbNote;
        readonly Label message;
        readonly Font docFont;

        FileItem item;
        int req;
        bool released;
        public event EventHandler HandlerLoaded;

        public FileItem Current { get { return item; } }

        public PreviewPane()
        {
            BackColor = Color.White;
            docFont = new Font("Malgun Gothic", 10f);

            header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = Ui.S(46);
            header.BackColor = Ui.NavBack;
            header.Padding = new Padding(Ui.S(6), Ui.S(4), Ui.S(4), Ui.S(4));
            header.Paint += delegate (object s, PaintEventArgs e) { using (Pen p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1); };

            icon = new PictureBox();
            icon.SizeMode = PictureBoxSizeMode.CenterImage;
            icon.Size = new Size(Ui.S(34), Ui.S(36));
            icon.Dock = DockStyle.Left;

            FlowLayoutPanel btns = new FlowLayoutPanel();
            btns.Dock = DockStyle.Right;
            btns.AutoSize = true;
            btns.WrapContents = false;
            btns.Padding = new Padding(0, Ui.S(5), 0, 0);
            btnPrev = new IconButton(Ui.G("", "◀"), "이전 쪽");
            btnNext = new IconButton(Ui.G("", "▶"), "다음 쪽");
            btnFit = new IconButton(Ui.G("", "□"), "창에 맞춤 / 실제 크기 (이미지를 두 번 클릭해도 됩니다)");
            btnOpen = new IconButton(Ui.G("", "열기"), "기본 프로그램으로 열기");
            btnMore = new IconButton(Ui.G("", "…"), "미리보기 방식 · 정보");
            btnMore.Click += delegate { ShowMoreMenu(); };
            btnPrev.Click += delegate { if (PdfShown) pdf.GoPage(pdf.CurrentPage - 1); else image.SetPage(image.Page - 1); };
            btnNext.Click += delegate { if (PdfShown) pdf.GoPage(pdf.CurrentPage + 1); else image.SetPage(image.Page + 1); };
            btnFit.Click += delegate { if (PdfShown) pdf.SetZoom(100); else image.ToggleFit(); };
            btnOpen.Click += delegate { if (item != null) Shell.Open(this, item.Path); };
            btns.Controls.AddRange(new Control[] { btnPrev, btnNext, btnFit, btnMore, btnOpen });

            Panel texts = new Panel();
            texts.Dock = DockStyle.Fill;
            lblName = new Label();
            lblName.Dock = DockStyle.Top;
            lblName.Height = Ui.S(19);
            lblName.Font = Ui.BoldFont;
            lblName.AutoEllipsis = true;
            lblName.TextAlign = ContentAlignment.BottomLeft;
            lblInfo = new Label();
            lblInfo.Dock = DockStyle.Fill;
            lblInfo.Font = Ui.SmallFont;
            lblInfo.ForeColor = Ui.SubText;
            lblInfo.AutoEllipsis = true;
            texts.Controls.Add(lblInfo);
            texts.Controls.Add(lblName);

            header.Controls.Add(texts);
            header.Controls.Add(btns);
            header.Controls.Add(icon);

            body = new Panel();
            body.Dock = DockStyle.Fill;
            body.BackColor = Color.White;

            image = new ImageView();
            image.Dock = DockStyle.Fill;
            image.InfoChanged += delegate { UpdateImageInfo(); };

            pdf = new PdfView();
            pdf.Dock = DockStyle.Fill;
            pdf.PageChanged += delegate { UpdatePdfButtons(); };
            pdf.UseHandlerRequested += delegate
            {
                if (item == null) return;
                handlerOnce = item.Path;
                ShowItem(item, true);
            };

            text = MakeText(Ui.MonoFont);
            host = new PreviewHandlerHost();
            host.Dock = DockStyle.Fill;

            fallback = new Panel();
            fallback.Dock = DockStyle.Fill;
            fallback.BackColor = Color.White;
            fbText = MakeText(docFont);
            fbText.Dock = DockStyle.Fill;
            fbPic = new PictureBox();
            fbPic.Dock = DockStyle.Top;
            fbPic.SizeMode = PictureBoxSizeMode.Zoom;
            fbPic.BackColor = Color.White;
            fbNote = new Label();
            fbNote.Dock = DockStyle.Top;
            fbNote.AutoSize = false;
            fbNote.ForeColor = Ui.SubText;
            fbNote.Font = Ui.SmallFont;
            fbNote.Padding = new Padding(Ui.S(8), Ui.S(6), Ui.S(8), Ui.S(4));
            fallback.Controls.Add(fbText);
            fallback.Controls.Add(fbPic);
            fallback.Controls.Add(fbNote);
            fallback.Resize += delegate { LayoutFallback(); };

            message = new Label();
            message.Dock = DockStyle.Fill;
            message.TextAlign = ContentAlignment.MiddleCenter;
            message.ForeColor = Ui.SubText;
            message.Padding = new Padding(Ui.S(12));

            htmlPanel = new Panel();
            htmlPanel.Dock = DockStyle.Fill;
            htmlPanel.BackColor = Color.White;
            htmlNote = new Label();
            htmlNote.Dock = DockStyle.Top;
            htmlNote.AutoSize = false;
            htmlNote.ForeColor = Ui.SubText;
            htmlNote.Font = Ui.SmallFont;
            htmlNote.Padding = new Padding(Ui.S(8), Ui.S(4), Ui.S(8), Ui.S(4));
            htmlNote.Visible = false;
            htmlPanel.Controls.Add(htmlNote);
            htmlPanel.Resize += delegate { LayoutNote(); };

            body.Controls.AddRange(new Control[] { image, pdf, text, host, fallback, htmlPanel, message });
            Controls.Add(body);
            Controls.Add(header);
            PreviewRegistry.Add(this);
            ShowItem(null, true);
        }

        RichTextBox MakeText(Font f)
        {
            RichTextBox t = new RichTextBox();
            t.Dock = DockStyle.Fill;
            t.ReadOnly = true;
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Color.White;
            t.Font = f;
            t.DetectUrls = false;
            t.WordWrap = true;
            t.HideSelection = false;
            ContextMenuStrip cm = Ui.NewMenu();
            ToolStripMenuItem copy = new ToolStripMenuItem("복사", null, delegate { t.Copy(); });
            ToolStripMenuItem all = new ToolStripMenuItem("모두 선택", null, delegate { t.SelectAll(); });
            ToolStripMenuItem wrap = new ToolStripMenuItem("자동 줄 바꿈", null, delegate (object s, EventArgs e) { t.WordWrap = !t.WordWrap; });
            cm.Opening += delegate { wrap.Checked = t.WordWrap; copy.Enabled = t.SelectionLength > 0; };
            cm.Items.AddRange(new ToolStripItem[] { copy, all, new ToolStripSeparator(), wrap });
            t.ContextMenuStrip = cm;
            return t;
        }

        void Only(Control c)
        {
            foreach (Control x in body.Controls) if (x != c) x.Visible = false;
            if (c != null) { c.Visible = true; c.BringToFront(); }
        }

        void ShowMessage(string s)
        {
            message.Text = s;
            Only(message);
        }

        void ClearAll()
        {
            host.Unload();
            image.Clear();
            pdf.Clear();
            text.Clear();
            fbText.Clear();
            if (fbPic.Image != null) { fbPic.Image.Dispose(); fbPic.Image = null; }
            fbNote.Text = "";
            btnPrev.Visible = btnNext.Visible = btnFit.Visible = false;
        }

        void SetHeader(FileItem it)
        {
            header.Visible = true;
            lblName.Text = it.Name;
            string type = it.Type ?? (it.IsDir ? "파일 폴더" : Shell.TypeName(it.Ext, false));
            List<string> parts = new List<string>();
            parts.Add(type);
            if (it.IsDrive)
            {
                if (it.Total > 0) parts.Add(Ui.Size(it.Free) + " 남음 / " + Ui.Size(it.Total));
            }
            else
            {
                if (!it.IsDir && it.Size >= 0) parts.Add(Ui.Size(it.Size));
                string d = Ui.Date(it.Modified);
                if (d != "") parts.Add(d);
            }
            lblInfo.Text = string.Join(" · ", parts.ToArray());
            Bitmap old = icon.Image as Bitmap;
            icon.Image = Shell.FileIcon(it.Path, true);
            if (old != null) old.Dispose();
            btnOpen.Visible = !it.IsDir;
        }

        void UpdateImageInfo()
        {
            if (item == null || !image.HasImage) return;
            lblInfo.Text = Shell.TypeName(item.Ext, false) + " · " + Ui.Size(item.Size) + " · " + image.Info;
            btnPrev.Visible = btnNext.Visible = image.Pages > 1;
            btnPrev.Enabled = image.Page > 0;
            btnNext.Enabled = image.Page < image.Pages - 1;
        }

        // 다른 스레드에서 읽고, 화면 스레드에서 보여줌 (그 사이 다른 파일을 고르면 버림)
        void Bg(int r, Func<object> work, Action<object> done, Action<Exception> fail)
        {
            Thread t = new Thread(delegate ()
            {
                object res = null; Exception err = null;
                try { res = work(); } catch (Exception ex) { err = ex; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate ()
                    {
                        if (r != req || IsDisposed)
                        {
                            IDisposable d = res as IDisposable;
                            if (d != null) d.Dispose();
                            return;
                        }
                        try
                        {
                            if (err == null) done(res);
                            else if (fail != null) fail(err);
                        }
                        catch (Exception ex) { Program.Log(ex); ShowMessage("미리보기를 만들지 못했습니다.\n" + ex.Message); }
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public void ShowItem(FileItem it, bool force)
        {
            if (it == null)
            {
                item = null; req++; released = false;
                ClearAll();
                header.Visible = false;
                ShowMessage("파일을 고르면 여기에 미리보기가 나옵니다.\n\n워드 · 한글 · PDF · 엑셀 · 파워포인트\n이미지 · 텍스트 · 동영상 등");
                return;
            }
            if (!force && !released && item != null && string.Equals(item.Path, it.Path, StringComparison.OrdinalIgnoreCase)
                && item.Modified == it.Modified && item.Size == it.Size) return;
            if (!IsHandleCreated) { ClearAll(); item = it; released = true; req++; return; }
            item = it;
            released = false;
            int r = ++req;
            ClearAll();
            SetHeader(it);

            if (it.IsDir || it.IsDrive) { ShowFolder(it, r); return; }
            string path = it.Path;
            string ext = (it.Ext ?? "").ToLowerInvariant();

            if (ImageExts.Contains(ext) && it.Size < 300L * 1024 * 1024)
            {
                ShowMessage("불러오는 중...");
                Bg(r, delegate ()
                {
                    byte[] b = DocText.ReadAll(path, 300L * 1024 * 1024);
                    MemoryStream ms;
                    Image im = ImageView.Load(b, out ms);
                    return new object[] { im, ms };
                }, delegate (object o)
                {
                    object[] a = (object[])o;
                    image.SetImage((Image)a[0], (MemoryStream)a[1]);
                    mode = "이미지";
                    btnFit.Visible = true;
                    Only(image);
                    UpdateImageInfo();
                }, delegate (Exception ex) { Fallback(it, r, "이미지를 읽지 못했습니다: " + ex.Message, false); });
                return;
            }

            if (TextExts.Contains(ext))
            {
                ShowMessage("불러오는 중...");
                Bg(r, delegate ()
                {
                    byte[] b = DocText.ReadAll(path, 2L * 1024 * 1024);
                    bool cut = it.Size > b.Length;
                    string s = DocText.Decode(b, cut);
                    if (s.IndexOf('\0') >= 0) s = s.Replace('\0', ' ');
                    if (cut) s += "\r\n\r\n… (앞부분 2 MB만 표시)";
                    return s;
                }, delegate (object o)
                {
                    text.WordWrap = ext == ".txt" || ext == ".md" || ext == ".log";
                    text.Text = (string)o;
                    mode = "텍스트";
                    Only(text);
                }, delegate (Exception ex) { ShowMessage("읽을 수 없습니다.\n" + ex.Message); });
                return;
            }

            if (ext == ".rtf")
            {
                ShowMessage("불러오는 중...");
                Bg(r, delegate () { return DocText.ReadAll(path, 30L * 1024 * 1024); }, delegate (object o)
                {
                    try { using (MemoryStream ms = new MemoryStream((byte[])o)) text.LoadFile(ms, RichTextBoxStreamType.RichText); }
                    catch { text.Text = DocText.Decode((byte[])o, false); }
                    Only(text);
                }, delegate (Exception ex) { ShowMessage("읽을 수 없습니다.\n" + ex.Message); });
                return;
            }

            bool own = DocRender.Can(ext) && !htmlBroken;
            Guid? h = AppSettings.UseHandlers ? PreviewHandlerHost.FindHandler(ext) : null;
            if (ext == ".pdf")
            {
                bool once = handlerOnce != null && string.Equals(handlerOnce, path, StringComparison.OrdinalIgnoreCase);
                if (!once) handlerOnce = null;
                if (!once && OwnPdf(h) && it.Size < 300L * 1024 * 1024) { ShowPdf(it, r, h); return; }
            }
            if (own && (h == null || AppSettings.OwnPreview.Contains(ext))) { ShowOwn(it, r, null); return; }
            if (h != null) { ShowHandler(it, r, h.Value, own); return; }
            Fallback(it, r, null, false);
        }

        // PDF를 QuadPane이 직접 그릴지 (설정·윈도우 PDF 엔진·등록된 처리기에 따라)
        // (윈도우 PDF 엔진을 쓸 수 있는지는 ShowPdf가 화면 스레드 밖에서 확인하고, 안 되면 처리기로 돌아감)
        bool OwnPdf(Guid? h)
        {
            if (AppSettings.PdfPreview == 2 && h != null) return false;
            if (WinPdf.Checked && !WinPdf.Available) return false;
            if (AppSettings.PdfPreview == 1) return true;
            return h == null || PreviewHandlerHost.IsPageLimited(h.Value);
        }

        bool PdfShown { get { return pdf.Visible && pdf.PageCount > 0; } }

        void UpdatePdfButtons()
        {
            if (!PdfShown) return;
            btnPrev.Visible = btnNext.Visible = pdf.PageCount > 1;
            btnPrev.Enabled = pdf.CurrentPage > 0;
            btnNext.Enabled = pdf.CurrentPage < pdf.PageCount - 1;
            btnFit.Visible = true;
        }

        // 윈도우 PDF 엔진으로 모든 쪽을 직접 그림 (PowerToys 처리기의 10쪽 제한 없음)
        void ShowPdf(FileItem it, int r, Guid? h)
        {
            string path = it.Path;
            string info = lblInfo.Text;
            ShowMessage("불러오는 중...");
            UiWatch.Doing("PDF 미리보기(직접): " + path);
            Bg(r, delegate ()
            {
                if (!WinPdf.Available) throw new InvalidOperationException("윈도우 PDF 엔진을 쓸 수 없습니다 — " + WinPdf.Error);
                return DocText.ReadAll(path, 300L * 1024 * 1024);
            }, delegate (object o)
            {
                byte[] data = (byte[])o;
                mode = "QuadPane PDF 보기 (윈도우 PDF 엔진, 쪽수 제한 없음)";
                Only(pdf);
                pdf.Open(delegate () { return WinPdf.Load(data); }, delegate (int n)
                {
                    if (r != req) return;
                    lblInfo.Text = info + " · " + n + "쪽";
                    UpdatePdfButtons();
                    if (HandlerLoaded != null) HandlerLoaded(this, EventArgs.Empty);
                }, delegate (string err)
                {
                    if (r != req) return;
                    PdfFailed(it, r, h, err);
                });
            }, delegate (Exception ex) { PdfFailed(it, r, h, ex.Message); });
        }

        // 직접 못 그리면 윈도우 처리기로, 그것도 없으면 글자만
        void PdfFailed(FileItem it, int r, Guid? h, string err)
        {
            lastError = "QuadPane PDF 보기: " + err;
            pdf.Clear();
            if (h != null) ShowHandler(it, r, h.Value, false);
            else Fallback(it, r, err, false);
        }

        void ShowHandler(FileItem it, int r, Guid clsid, bool own)
        {
            string path = it.Path;
            UiWatch.Doing("미리보기(윈도우 처리기 " + clsid.ToString("B") + "): " + path);
            {
                ShowMessage("불러오는 중...");
                message.Refresh();
                BeginInvoke((MethodInvoker)delegate ()
                {
                    if (r != req || IsDisposed) return;
                    Only(host);
                    string err = host.Open(path, clsid);
                    if (r != req) { host.Unload(); return; }
                    if (err != null)
                    {
                        lastError = err;
                        if (own) ShowOwn(it, r, err); else Fallback(it, r, err, true);
                    }
                    else
                    {
                        mode = "윈도우 미리보기 처리기";
                        if (HandlerLoaded != null) HandlerLoaded(this, EventArgs.Empty);
                    }
                });
            }
        }

        // 한글·파워포인트·메일을 직접 HTML로 그려서 보여줌
        void ShowOwn(FileItem it, int r, string handlerError)
        {
            string path = it.Path;
            string key = PreviewTemp.Key(path, it.Modified, it.Size);
            ShowMessage("불러오는 중...");
            Bg(r, delegate ()
            {
                DocView v = PreviewTemp.Get(key);
                if (v == null) { v = DocRender.Make(path); PreviewTemp.Put(key, v); }
                return v;
            }, delegate (object o)
            {
                DocView v = (DocView)o;
                if (!EnsureHtml()) { Fallback(it, r, handlerError, handlerError != null); return; }
                string note = handlerError != null ? "윈도우 미리보기 처리기가 열지 못해 QuadPane이 직접 그렸습니다. (" + handlerError + ")" : v.Note;
                htmlNote.Text = note ?? "";
                htmlNote.Visible = !string.IsNullOrEmpty(note);
                LayoutNote();
                html.ShowDoc(v);
                Only(htmlPanel);
                mode = "QuadPane이 직접 그림";
                if (v.Pages > 1) lblInfo.Text += " · " + v.Pages + (IsSlides(it.Ext) ? "장" : "쪽");
            }, delegate (Exception ex)
            {
                Program.Log(ex);
                lastError = ex.Message;
                Fallback(it, r, handlerError ?? ("문서를 직접 그리지 못해 글자만 보여줍니다. (" + ex.Message + ")"), handlerError != null);
            });
        }

        static bool IsSlides(string ext)
        {
            string e = (ext ?? "").ToLowerInvariant();
            return e.StartsWith(".pp") || e.StartsWith(".pot");
        }

        bool EnsureHtml()
        {
            if (html != null) return true;
            if (htmlBroken) return false;
            try
            {
                html = new HtmlView();
                html.Dock = DockStyle.Fill;
                html.Loaded += delegate { if (HandlerLoaded != null) HandlerLoaded(this, EventArgs.Empty); };
                htmlPanel.Controls.Add(html);
                html.BringToFront();
                return true;
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                htmlBroken = true;
                html = null;
                return false;
            }
        }

        void LayoutNote()
        {
            if (!htmlNote.Visible) return;
            Size need = TextRenderer.MeasureText(htmlNote.Text, htmlNote.Font, new Size(Math.Max(50, htmlPanel.Width - Ui.S(16)), 0), TextFormatFlags.WordBreak);
            htmlNote.Height = need.Height + Ui.S(10);
        }

        void ShowMoreMenu()
        {
            ContextMenuStrip m = Ui.NewMenu();
            string ext = item != null && !item.IsDir ? (item.Ext ?? "").ToLowerInvariant() : "";
            bool can = ext.Length > 0 && DocRender.Can(ext);
            ToolStripMenuItem own = new ToolStripMenuItem(can ? "'" + ext + "' 파일은 QuadPane이 직접 그리기" : "직접 그리기 (한글·파워포인트·메일만)");
            own.Enabled = can;
            own.Checked = can && AppSettings.OwnPreview.Contains(ext);
            own.ToolTipText = "켜면 윈도우 미리보기 처리기가 있어도 QuadPane이 직접 그립니다. 처리기가 느리거나 흐릿하게 나올 때 쓰세요.";
            own.Click += delegate
            {
                if (AppSettings.OwnPreview.Contains(ext)) AppSettings.OwnPreview.Remove(ext); else AppSettings.OwnPreview.Add(ext);
                AppSettings.Save();
                if (item != null) ShowItem(item, true);
            };
            m.Items.Add(own);
            if (ext == ".pdf")
            {
                ToolStripMenuItem pm = new ToolStripMenuItem("PDF 미리보기 방식");
                string[] names = {
                    "자동 — 10쪽 제한 처리기(PowerToys)거나 처리기가 없으면 QuadPane이 직접",
                    "항상 QuadPane이 직접 그리기 (쪽수 제한 없음)",
                    "항상 윈도우 미리보기 처리기" };
                for (int i = 0; i < names.Length; i++)
                {
                    int k = i;
                    ToolStripMenuItem it = new ToolStripMenuItem(names[i], null, delegate
                    {
                        AppSettings.PdfPreview = k;
                        AppSettings.Save();
                        handlerOnce = null;
                        if (item != null) ShowItem(item, true);
                    });
                    it.Checked = AppSettings.PdfPreview == i;
                    pm.DropDownItems.Add(it);
                }
                if (!WinPdf.Available)
                {
                    pm.DropDownItems.Add(new ToolStripSeparator());
                    ToolStripMenuItem na = new ToolStripMenuItem("(이 PC에서는 윈도우 PDF 엔진을 쓸 수 없어 직접 그리기 불가)");
                    na.Enabled = false;
                    pm.DropDownItems.Add(na);
                }
                m.Items.Add(pm);
            }
            m.Items.Add("다시 불러오기", null, delegate { if (item != null) ShowItem(item, true); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("미리보기 정보...", null, delegate { ShowInfo(); });
            m.Closed += delegate { Program.Post(delegate { m.Dispose(); }); };
            m.Show(btnMore, new Point(0, btnMore.Height));
        }

        void ShowInfo()
        {
            if (item == null) return;
            string ext = (item.Ext ?? "").ToLowerInvariant();
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("파일: ").Append(item.Name).Append("\n");
            sb.Append("지금 보이는 방식: ").Append(mode.Length > 0 ? mode : "-").Append("\n\n");
            Guid? h = PreviewHandlerHost.FindHandler(ext);
            if (h == null) sb.Append("윈도우 미리보기 처리기: 없음 (이 PC에 '").Append(ext).Append("'용 처리기가 등록되어 있지 않음)\n");
            else sb.Append("윈도우 미리보기 처리기:\n").Append(PreviewHandlerHost.Describe(h.Value)).Append("\n");
            if (!AppSettings.UseHandlers) sb.Append("(설정에서 윈도우 미리보기 처리기 사용이 꺼져 있음)\n");
            if (ext == ".pdf")
            {
                string[] pm = { "자동", "항상 QuadPane이 직접", "항상 윈도우 처리기" };
                sb.Append("\nPDF 미리보기 방식: ").Append(pm[AppSettings.PdfPreview]).Append("\n");
                sb.Append("윈도우 PDF 엔진(쪽수 제한 없음): ").Append(WinPdf.Available ? "쓸 수 있음" : "쓸 수 없음 — " + WinPdf.Error).Append("\n");
                if (h != null && PreviewHandlerHost.IsPageLimited(h.Value)) sb.Append("등록된 처리기는 PowerToys PDF 처리기로, 앞 10쪽만 보여줍니다.\n");
                if (PdfShown) sb.Append("지금 문서: ").Append(pdf.PageCount).Append("쪽, ").Append(pdf.CurrentPage + 1).Append("쪽 보는 중, 배율 ").Append(pdf.Zoom).Append("%\n");
            }
            if (DocRender.Can(ext)) sb.Append("\nQuadPane 직접 그리기: 지원").Append(AppSettings.OwnPreview.Contains(ext) ? " (이 형식은 항상 직접 그림)" : " (처리기가 없거나 실패하면 직접 그림)").Append("\n");
            if (!string.IsNullOrEmpty(lastError)) sb.Append("\n마지막 오류: ").Append(lastError).Append("\n");
            if (htmlBroken) sb.Append("\n문서 보기 창(IE 엔진)을 만들 수 없어 글자만 보여줍니다.\n");
            Ui.Info(FindForm(), sb.ToString());
        }

        void Fallback(FileItem it, int r, string handlerError, bool fromHandler)
        {
            mode = "글자만 (직접 읽음)";
            string path = it.Path;
            string ext = (it.Ext ?? "").ToLowerInvariant();
            ShowMessage("불러오는 중...");
            Bg(r, delegate ()
            {
                DocText.Result res = null;
                string err = null;
                try
                {
                    if (ext == ".hwp" || ext == ".hwt") res = DocText.Hwp(path);
                    else if (ZipDocExts.Contains(ext)) res = DocText.Zipped(path);
                    else if (ext == ".zip") { res = new DocText.Result(); res.Text = DocText.ZipList(path); }
                    else if (ext == ".lnk")
                    {
                        res = new DocText.Result();
                        string target = Shell.ResolveShortcut(path);
                        res.Text = target == null ? "" : "바로 가기 대상:\r\n" + target;
                        res.Image = Shell.Thumbnail(path, Ui.S(96), false);
                    }
                    else if (SourceAsText.Contains(ext))
                    {
                        res = new DocText.Result();
                        byte[] b = DocText.ReadAll(path, 2L * 1024 * 1024);
                        res.Text = DocText.Decode(b, it.Size > b.Length);
                    }
                }
                catch (Exception ex) { err = ex.Message; res = null; }
                if (res == null) res = new DocText.Result();
                if (res.Image == null && string.IsNullOrEmpty(res.Text))
                {
                    res.Image = Shell.Thumbnail(path, Ui.S(480), true);
                    if (res.Image == null) res.Image = Shell.Thumbnail(path, Ui.S(256), false);
                }
                if (err != null) res.Note = "내용을 읽지 못했습니다: " + err;
                return res;
            }, delegate (object o)
            {
                DocText.Result res = (DocText.Result)o;
                List<string> notes = new List<string>();
                if (fromHandler && handlerError != null) notes.Add("윈도우 미리보기 처리기가 이 파일을 열지 못해 직접 읽은 내용을 보여줍니다. (" + handlerError + ")");
                else if (handlerError != null) notes.Add(handlerError);
                else notes.Add(NoHandlerNote(ext, res));
                if (!string.IsNullOrEmpty(res.Note)) notes.Add(res.Note);
                ShowFallback(res.Image, res.Text, string.Join("\n", notes.ToArray()).Trim());
            }, delegate (Exception ex) { ShowMessage("미리보기를 만들지 못했습니다.\n" + ex.Message); });
        }

        static string NoHandlerNote(string ext, DocText.Result res)
        {
            bool hasText = !string.IsNullOrEmpty(res.Text);
            switch (ext)
            {
                case ".pdf": return "PDF 미리보기 처리기가 없습니다. Adobe Acrobat Reader나 Microsoft Edge를 PDF 기본 앱으로 지정하면 문서가 그대로 보입니다.";
                case ".hwp": case ".hwt": case ".hwpx": case ".hwtx":
                    return hasText ? "본문 글자를 직접 읽어 보여줍니다. (한컴오피스 미리보기 처리기가 있으면 문서 모양 그대로 보입니다)" : "";
                case ".doc": case ".xls": case ".ppt":
                    return "Microsoft Office가 설치되어 있으면 미리보기가 됩니다.";
                case ".docx": case ".docm": case ".pptx":
                    return hasText ? "본문 글자를 직접 읽어 보여줍니다. (Microsoft Office가 있으면 문서 모양 그대로 보입니다)" : "";
                case ".xlsx": case ".xlsm":
                    return hasText ? "Microsoft Office가 있으면 문서 모양 그대로 보입니다." : "";
                case ".lnk": return "";
                case ".zip": return "";
                default:
                    return (res.Image == null && !hasText) ? "이 형식은 미리보기를 지원하지 않습니다." : "";
            }
        }

        void ShowFallback(Image img, string txt, string note)
        {
            if (fbPic.Image != null) fbPic.Image.Dispose();
            fbPic.Image = img;
            fbPic.Visible = img != null;
            fbText.Text = txt ?? "";
            fbText.Visible = !string.IsNullOrEmpty(txt);
            fbNote.Text = note ?? "";
            fbNote.Visible = !string.IsNullOrEmpty(note);
            if (img == null && string.IsNullOrEmpty(txt))
            {
                Bitmap big = item != null ? Shell.FileIcon(item.Path, true) : null;
                if (big != null) { fbPic.Image = big; fbPic.SizeMode = PictureBoxSizeMode.CenterImage; fbPic.Visible = true; }
            }
            else fbPic.SizeMode = PictureBoxSizeMode.Zoom;
            Only(fallback);
            LayoutFallback();
        }

        void LayoutFallback()
        {
            if (fbNote.Visible)
            {
                Size need = TextRenderer.MeasureText(fbNote.Text, fbNote.Font, new Size(Math.Max(50, fallback.Width - Ui.S(16)), 0), TextFormatFlags.WordBreak);
                fbNote.Height = need.Height + Ui.S(12);
            }
            if (fbPic.Visible && fbPic.Image != null)
            {
                int avail = fallback.Height - (fbNote.Visible ? fbNote.Height : 0);
                if (!fbText.Visible) fbPic.Height = Math.Max(Ui.S(40), avail);
                else
                {
                    double ar = (double)fbPic.Image.Height / Math.Max(1, fbPic.Image.Width);
                    int want = (int)Math.Min(fallback.Width * ar, avail * 0.45);
                    fbPic.Height = Math.Max(Ui.S(60), want);
                }
            }
        }

        void ShowFolder(FileItem it, int r)
        {
            string path = it.Path;
            if (it.IsDrive)
            {
                List<string> lines = new List<string>();
                lines.Add(it.Name);
                lines.Add("");
                if (it.Total > 0)
                {
                    lines.Add("전체 크기: " + Ui.Size(it.Total));
                    lines.Add("사용 중: " + Ui.Size(it.Total - it.Free) + " (" + Math.Round(100.0 * (it.Total - it.Free) / it.Total) + "%)");
                    lines.Add("사용 가능: " + Ui.Size(it.Free));
                }
                else lines.Add("드라이브가 준비되지 않았습니다.");
                if (!string.IsNullOrEmpty(it.DriveFormat)) lines.Add("파일 시스템: " + it.DriveFormat);
                ShowFallback(Shell.FileIcon(path, true), string.Join("\r\n", lines.ToArray()), null);
                fbPic.SizeMode = PictureBoxSizeMode.CenterImage;
                return;
            }
            ShowMessage("폴더 내용을 세는 중...");
            Bg(r, delegate ()
            {
                int dirs = 0, files = 0; long size = 0; bool more = false;
                List<string> names = new List<string>();
                try
                {
                    foreach (FileSystemInfo fi in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        bool hidden = (fi.Attributes & FileAttributes.Hidden) != 0;
                        if (hidden && !AppSettings.ShowHidden) continue;
                        if ((fi.Attributes & FileAttributes.Directory) != 0) dirs++;
                        else { files++; try { size += ((FileInfo)fi).Length; } catch { } }
                        if (names.Count < 40) names.Add(((fi.Attributes & FileAttributes.Directory) != 0 ? "[폴더] " : "") + fi.Name);
                        if (dirs + files >= 100000) { more = true; break; }
                    }
                }
                catch (Exception ex) { return "열 수 없습니다: " + ex.Message; }
                string s = "폴더 " + dirs + "개, 파일 " + files + "개" + (more ? " 이상" : "") + "\r\n파일 크기 합계(하위 폴더 제외): " + Ui.Size(size) + "\r\n\r\n";
                s += string.Join("\r\n", names.ToArray());
                if (dirs + files > names.Count) s += "\r\n…";
                return s;
            }, delegate (object o)
            {
                ShowFallback(Shell.FileIcon(path, true), (string)o, null);
                fbPic.SizeMode = PictureBoxSizeMode.CenterImage;
                fbPic.Height = Ui.S(56);
            }, null);
        }

        // 파일 작업(이름 바꾸기·삭제·이동) 전에 파일을 놓아 줌
        public void ReleaseIfAffected(string[] paths)
        {
            if (item == null || !host.Loaded) return;
            foreach (string p in paths)
            {
                if (string.Equals(item.Path, p, StringComparison.OrdinalIgnoreCase) || FileOps.IsInside(item.Path, p))
                {
                    Release();
                    return;
                }
            }
        }

        public void Release()
        {
            if (host.Loaded)
            {
                host.Unload();
                released = true;
                ShowMessage("파일 작업을 위해 미리보기를 잠시 닫았습니다.");
            }
        }

        // 탭이 가려질 때: 무거운 미리보기 처리기는 내려 둠
        public void Suspend()
        {
            req++;
            if (host.Loaded) host.Unload();
            if (html != null) html.Clear();
            released = true;
        }

        public bool HostHasFocus { get { return host.FocusInside() || (html != null && html.FocusInside()); } }

        public void ClearPreview() { ShowItem(null, true); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                PreviewRegistry.Remove(this);
                host.Unload();
                image.Clear();
                if (fbPic.Image != null) fbPic.Image.Dispose();
                docFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
