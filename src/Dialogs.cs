using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace QuadPane
{
    static class InputBox
    {
        public static string Show(IWin32Window owner, string title, string prompt, string value)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.Font = Ui.Font;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.AutoScaleMode = AutoScaleMode.None;
                f.ClientSize = new Size(Ui.S(380), Ui.S(118));
                Label l = new Label(); l.Text = prompt; l.SetBounds(Ui.S(14), Ui.S(14), Ui.S(350), Ui.S(20));
                TextBox t = new TextBox(); t.Text = value ?? ""; t.SetBounds(Ui.S(14), Ui.S(38), Ui.S(350), Ui.S(24));
                Button ok = new Button(); ok.Text = "확인"; ok.DialogResult = DialogResult.OK; ok.SetBounds(Ui.S(196), Ui.S(78), Ui.S(80), Ui.S(28));
                Button cancel = new Button(); cancel.Text = "취소"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(Ui.S(284), Ui.S(78), Ui.S(80), Ui.S(28));
                f.Controls.AddRange(new Control[] { l, t, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.Shown += delegate { t.Focus(); t.SelectAll(); };
                return f.ShowDialog(owner) == DialogResult.OK ? t.Text : null;
            }
        }
    }

    class SettingsDialog : Form
    {
        readonly CheckBox cRestore, cHidden, cSystem, cHandlers, cNewSame, cLink, cViewAll, cTabColor, cTabInherit, cUpdate;
        readonly ComboBox cbView;
        readonly RadioButton rEqual, rFit;
        readonly NumericUpDown nDelay, nDepth, nMaxW, nMinW, nMenuFont, nTabFont, nListFont;
        readonly TextBox tRoots;
        readonly ListView lvColors;
        readonly ImageList swatches;
        readonly Dictionary<string, Color> colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        readonly TabControl tabs;
        public bool ApplyViewToAll { get { return cViewAll.Checked; } }
        public bool ColorsChanged { get; private set; }

        public SettingsDialog() : this(0) { }

        public SettingsDialog(int page)
        {
            Text = "설정";
            Font = Ui.Font;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            int W = Ui.S(560);

            tabs = new TabControl();
            tabs.SetBounds(Ui.S(10), Ui.S(10), W - Ui.S(20), Ui.S(440));
            Controls.Add(tabs);
            TabPage pGen = Page("일반"), pLook = Page("탭·글자 크기"), pColor = Page("폴더 색"), pCase = Page("사건 폴더");

            // ---------- 일반 ----------
            int y = Ui.S(14);
            cRestore = Check(pGen, "시작할 때 지난번 탭과 창 배치 그대로 열기", AppSettings.RestoreTabs, ref y);
            cNewSame = Check(pGen, "새 탭은 지금 폴더로 열기 (끄면 '내 PC'로 열기)", AppSettings.NewTabSame, ref y);
            cLink = Check(pGen, "4창에서 가로 분할선을 왼쪽·오른쪽 함께 움직이기", AppSettings.LinkSplitters, ref y);
            Lbl(pGen, "새 탭 보기 방식:", Ui.S(14), y + Ui.S(4), Ui.S(120));
            cbView = new ComboBox(); cbView.DropDownStyle = ComboBoxStyle.DropDownList;
            cbView.Items.AddRange(new object[] { "자세히", "큰 아이콘", "목록", "미리 보기 그림 (썸네일)" });
            cbView.SelectedIndex = Math.Max(0, Math.Min(3, AppSettings.DefaultView));
            cbView.SetBounds(Ui.S(136), y, Ui.S(170), Ui.S(24));
            cViewAll = new CheckBox(); cViewAll.Text = "열린 탭에도 적용"; cViewAll.SetBounds(Ui.S(318), y + Ui.S(1), Ui.S(180), Ui.S(24));
            pGen.Controls.Add(cbView); pGen.Controls.Add(cViewAll);
            y += Ui.S(40);
            cHidden = Check(pGen, "숨김 파일 표시", AppSettings.ShowHidden, ref y);
            cSystem = Check(pGen, "보호된 운영 체제 파일도 표시 (권장하지 않음)", AppSettings.ShowSystem, ref y);
            y += Ui.S(8);
            cHandlers = Check(pGen, "윈도우 미리보기 처리기 사용 (워드·엑셀·한글·PDF 등)", AppSettings.UseHandlers, ref y);
            Lbl(pGen, "파일을 고른 뒤 미리보기까지 기다리는 시간 (밀리초):", Ui.S(14), y + Ui.S(4), Ui.S(330));
            nDelay = Num(pGen, 50, 3000, 50, 0, AppSettings.PreviewDelay, Ui.S(350), y, Ui.S(90));
            y += Ui.S(40);
            cUpdate = Check(pGen, "새 버전이 나오면 자동으로 받아 바꾸기 (GitHub 릴리스 확인)", AppSettings.AutoUpdate, ref y);

            // ---------- 탭·글자 크기 ----------
            y = Ui.S(12);
            Lbl(pLook, "탭 폭", Ui.S(14), y, Ui.S(200)).Font = Ui.BoldFont;
            y += Ui.S(26);
            rEqual = new RadioButton(); rEqual.Text = "모든 탭을 같은 폭으로 (탭이 많으면 최소 폭까지 줄임)"; rEqual.SetBounds(Ui.S(22), y, Ui.S(480), Ui.S(24));
            y += Ui.S(26);
            rFit = new RadioButton(); rFit.Text = "탭마다 폴더 이름 길이에 맞추기"; rFit.SetBounds(Ui.S(22), y, Ui.S(480), Ui.S(24));
            rEqual.Checked = !AppSettings.TabFitText; rFit.Checked = AppSettings.TabFitText;
            pLook.Controls.Add(rEqual); pLook.Controls.Add(rFit);
            y += Ui.S(32);
            Lbl(pLook, "최대 폭:", Ui.S(22), y + Ui.S(3), Ui.S(64));
            nMaxW = Num(pLook, AppSettings.TabWidthMin + 20, AppSettings.TabWidthMax, 10, 0, AppSettings.TabMaxWidth, Ui.S(88), y, Ui.S(70));
            Lbl(pLook, "최소 폭:", Ui.S(176), y + Ui.S(3), Ui.S(64));
            nMinW = Num(pLook, AppSettings.TabWidthMin, AppSettings.TabWidthMax, 10, 0, AppSettings.TabMinWidth, Ui.S(242), y, Ui.S(70));
            Lbl(pLook, "(100% 화면 기준 점 수)", Ui.S(322), y + Ui.S(3), Ui.S(190)).ForeColor = Ui.SubText;
            y += Ui.S(34);
            string[] pn = { "넓게", "보통", "좁게", "아주 좁게" };
            int[][] pv = { new int[] { 260, 120 }, new int[] { 210, 96 }, new int[] { 150, 72 }, new int[] { 100, 48 } };
            for (int i = 0; i < pn.Length; i++)
            {
                int[] v = pv[i];
                Button b = new Button(); b.Text = pn[i]; b.SetBounds(Ui.S(22) + i * Ui.S(92), y, Ui.S(86), Ui.S(28));
                b.Click += delegate { nMaxW.Value = v[0]; nMinW.Value = v[1]; };
                pLook.Controls.Add(b);
            }
            y += Ui.S(34);
            Lbl(pLook, "탭 줄에서 Ctrl+마우스 휠로도 탭 폭을 바꿀 수 있습니다.", Ui.S(22), y, Ui.S(480)).ForeColor = Ui.SubText;
            y += Ui.S(36);
            Lbl(pLook, "글자 크기 (pt, 기본 9)", Ui.S(14), y, Ui.S(300)).Font = Ui.BoldFont;
            y += Ui.S(28);
            Lbl(pLook, "메뉴·도구 모음:", Ui.S(22), y + Ui.S(3), Ui.S(150));
            nMenuFont = Num(pLook, 7, 20, 0.5m, 1, (decimal)AppSettings.MenuFontSize, Ui.S(178), y, Ui.S(70));
            y += Ui.S(32);
            Lbl(pLook, "탭:", Ui.S(22), y + Ui.S(3), Ui.S(150));
            nTabFont = Num(pLook, 7, 20, 0.5m, 1, (decimal)AppSettings.TabFontSize, Ui.S(178), y, Ui.S(70));
            y += Ui.S(32);
            Lbl(pLook, "파일 목록·폴더 트리:", Ui.S(22), y + Ui.S(3), Ui.S(150));
            nListFont = Num(pLook, 7, 20, 0.5m, 1, (decimal)AppSettings.ListFontSize, Ui.S(178), y, Ui.S(70));
            Button same = new Button(); same.Text = "모두 9 (기본)"; same.SetBounds(Ui.S(270), y - Ui.S(64) + Ui.S(1), Ui.S(110), Ui.S(28));
            same.Click += delegate { nMenuFont.Value = nTabFont.Value = nListFont.Value = 9; };
            Button big = new Button(); big.Text = "모두 11 (크게)"; big.SetBounds(Ui.S(270), y - Ui.S(32) + Ui.S(1), Ui.S(110), Ui.S(28));
            big.Click += delegate { nMenuFont.Value = nTabFont.Value = nListFont.Value = 11; };
            pLook.Controls.Add(same); pLook.Controls.Add(big);
            y += Ui.S(34);
            Lbl(pLook, "파일을 마우스 오른쪽 단추로 눌렀을 때 나오는 윈도우 메뉴는 윈도우 설정의 글자 크기를 따릅니다.", Ui.S(22), y, Ui.S(490)).ForeColor = Ui.SubText;

            // ---------- 폴더 색 ----------
            y = Ui.S(12);
            cTabColor = Check(pColor, "색을 지정한 폴더를 연 탭은 그 탭만 같은 색으로 칠하기", AppSettings.TabColor, ref y);
            cTabInherit = Check(pColor, "그 폴더 안의 하위 폴더로 들어가도 탭 색 유지", AppSettings.TabColorInherit, ref y);
            cTabInherit.Left = Ui.S(34); cTabInherit.Width = Ui.S(460);
            cTabColor.CheckedChanged += delegate { cTabInherit.Enabled = cTabColor.Checked; };
            cTabInherit.Enabled = cTabColor.Checked;
            y += Ui.S(6);
            Lbl(pColor, "색을 지정한 폴더:", Ui.S(14), y, Ui.S(300));
            y += Ui.S(22);
            foreach (KeyValuePair<string, Color> kv in FolderColors.Map) colors[kv.Key] = kv.Value;
            swatches = new ImageList(); swatches.ColorDepth = ColorDepth.Depth32Bit; swatches.ImageSize = new Size(Ui.S(16), Ui.S(16));
            IntPtr swatchHandle = swatches.Handle;   // 먼저 만들어 두면 Add가 그림을 바로 복사함 (넣은 뒤 원본을 지워도 안전)
            lvColors = new ListView();
            lvColors.View = View.Details; lvColors.FullRowSelect = true; lvColors.HideSelection = false; lvColors.MultiSelect = true;
            lvColors.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lvColors.SmallImageList = swatches;
            lvColors.Columns.Add("색", Ui.S(80));
            lvColors.Columns.Add("폴더", Ui.S(300));
            lvColors.SetBounds(Ui.S(14), y, Ui.S(390), Ui.S(250));
            pColor.Controls.Add(lvColors);
            int bx = Ui.S(412), bw = Ui.S(104);
            Button add = new Button(); add.Text = "폴더 추가..."; add.SetBounds(bx, y, bw, Ui.S(28));
            Button chg = new Button(); chg.Text = "색 바꾸기 ▾"; chg.SetBounds(bx, y + Ui.S(34), bw, Ui.S(28));
            Button del = new Button(); del.Text = "지우기"; del.SetBounds(bx, y + Ui.S(68), bw, Ui.S(28));
            Button open = new Button(); open.Text = "폴더 열기"; open.SetBounds(bx, y + Ui.S(110), bw, Ui.S(28));
            pColor.Controls.AddRange(new Control[] { add, chg, del, open });
            add.Click += delegate
            {
                string p = F.PickFolder(this, null);
                string n = FolderColors.Norm(p);
                if (n == null) return;
                if (!colors.ContainsKey(n)) colors[n] = FolderColors.Palette[6];
                FillColors(n);
                ShowPalette(chg);
            };
            chg.Click += delegate { if (lvColors.SelectedItems.Count > 0) ShowPalette(chg); };
            del.Click += delegate
            {
                foreach (ListViewItem it in lvColors.SelectedItems) colors.Remove((string)it.Tag);
                FillColors(null);
            };
            open.Click += delegate
            {
                if (lvColors.SelectedItems.Count == 0) return;
                string p = (string)lvColors.SelectedItems[0].Tag;
                try { if (System.IO.Directory.Exists(p)) Shell.ShowInExplorer(p, false); else Ui.Info(this, "폴더를 찾지 못했습니다.\n" + p); } catch { }
            };
            lvColors.DoubleClick += delegate { if (lvColors.SelectedItems.Count > 0) ShowPalette(chg); };
            lvColors.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) del.PerformClick(); };
            y += Ui.S(258);
            Label hint = Lbl(pColor, "파일 목록에서 폴더를 마우스 오른쪽 단추로 누르거나, 탭을 오른쪽 단추로 눌러\n'폴더 색'을 고를 수도 있습니다.", Ui.S(14), y, Ui.S(500));
            hint.Height = Ui.S(36); hint.ForeColor = Ui.SubText;
            FillColors(null);

            // ---------- 사건 폴더 ----------
            y = Ui.S(14);
            Label lr = Lbl(pCase, "사건 폴더 기준 위치 (한 줄에 하나)\n주소줄에 사건번호·폴더 이름 일부를 넣으면 여기서 찾습니다.", Ui.S(14), y, Ui.S(500));
            lr.Height = Ui.S(38);
            y += Ui.S(42);
            tRoots = new TextBox();
            tRoots.Multiline = true; tRoots.ScrollBars = ScrollBars.Vertical; tRoots.AcceptsReturn = true;
            tRoots.Text = string.Join("\r\n", AppSettings.CaseRoots.ToArray());
            tRoots.SetBounds(Ui.S(14), y, Ui.S(392), Ui.S(140));
            pCase.Controls.Add(tRoots);
            Button addRoot = new Button(); addRoot.Text = "폴더 추가..."; addRoot.SetBounds(Ui.S(414), y, Ui.S(100), Ui.S(28));
            addRoot.Click += delegate
            {
                string p = F.PickFolder(this, null);
                if (p == null) return;
                tRoots.Text = (tRoots.Text.TrimEnd() + "\r\n" + p).Trim();
            };
            pCase.Controls.Add(addRoot);
            y += Ui.S(152);
            Lbl(pCase, "찾을 하위 폴더 깊이 (기준 위치 아래 몇 단계까지):", Ui.S(14), y + Ui.S(3), Ui.S(330));
            nDepth = Num(pCase, 1, 6, 1, 0, AppSettings.CaseDepth, Ui.S(350), y, Ui.S(60));

            // ---------- 확인·취소 ----------
            int by = tabs.Bottom + Ui.S(10);
            Button ok = new Button(); ok.Text = "확인"; ok.DialogResult = DialogResult.OK; ok.SetBounds(W - Ui.S(190), by, Ui.S(84), Ui.S(30));
            Button cancel = new Button(); cancel.Text = "취소"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(W - Ui.S(100), by, Ui.S(84), Ui.S(30));
            ClientSize = new Size(W, by + Ui.S(42));
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            tabs.SelectedIndex = Math.Max(0, Math.Min(tabs.TabPages.Count - 1, page));
            ok.Click += delegate { Apply(); };
            FormClosed += delegate { swatches.Dispose(); };
        }

        void Apply()
        {
            AppSettings.RestoreTabs = cRestore.Checked;
            AppSettings.NewTabSame = cNewSame.Checked;
            AppSettings.LinkSplitters = cLink.Checked;
            AppSettings.ShowHidden = cHidden.Checked;
            AppSettings.ShowSystem = cSystem.Checked;
            AppSettings.UseHandlers = cHandlers.Checked;
            AppSettings.AutoUpdate = cUpdate.Checked;
            AppSettings.PreviewDelay = (int)nDelay.Value;
            AppSettings.DefaultView = Math.Max(0, cbView.SelectedIndex);
            AppSettings.CaseDepth = (int)nDepth.Value;
            AppSettings.CaseRoots.Clear();
            foreach (string line in tRoots.Lines)
            {
                string r = line.Trim().Trim('"');
                if (r.Length > 0 && !AppSettings.CaseRoots.Contains(r)) AppSettings.CaseRoots.Add(r);
            }
            AppSettings.TabFitText = rFit.Checked;
            AppSettings.TabMaxWidth = (int)nMaxW.Value;
            AppSettings.TabMinWidth = (int)nMinW.Value;
            AppSettings.MenuFontSize = (float)nMenuFont.Value;
            AppSettings.TabFontSize = (float)nTabFont.Value;
            AppSettings.ListFontSize = (float)nListFont.Value;
            AppSettings.ClampLook();
            bool tabColorChanged = AppSettings.TabColor != cTabColor.Checked || AppSettings.TabColorInherit != cTabInherit.Checked;
            AppSettings.TabColor = cTabColor.Checked;
            AppSettings.TabColorInherit = cTabInherit.Checked;
            bool same = colors.Count == FolderColors.Map.Count;
            if (same)
                foreach (KeyValuePair<string, Color> kv in colors)
                {
                    Color c;
                    if (!FolderColors.Map.TryGetValue(kv.Key, out c) || c.ToArgb() != kv.Value.ToArgb()) { same = false; break; }
                }
            if (!same)
            {
                FolderColors.Map.Clear();
                foreach (KeyValuePair<string, Color> kv in colors) FolderColors.Map[kv.Key] = kv.Value;
            }
            ColorsChanged = !same || tabColorChanged;
        }

        void FillColors(string select)
        {
            lvColors.BeginUpdate();
            lvColors.Items.Clear();
            swatches.Images.Clear();
            Dictionary<int, int> img = new Dictionary<int, int>();
            List<string> keys = new List<string>(colors.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (string k in keys)
            {
                Color c = colors[k];
                int ii;
                if (!img.TryGetValue(c.ToArgb(), out ii))
                {
                    using (Bitmap b = FolderColors.Swatch(c, Ui.S(16))) swatches.Images.Add(b);
                    ii = swatches.Images.Count - 1;
                    img[c.ToArgb()] = ii;
                }
                ListViewItem it = new ListViewItem(FolderColors.NameOf(c), ii);
                it.SubItems.Add(k);
                it.Tag = k;
                lvColors.Items.Add(it);
                if (select != null && string.Equals(k, select, StringComparison.OrdinalIgnoreCase)) { it.Selected = true; it.Focused = true; it.EnsureVisible(); }
            }
            if (lvColors.Items.Count == 0)
            {
                ListViewItem none = new ListViewItem("");
                none.SubItems.Add("(아직 없음)");
                none.ForeColor = Ui.SubText;
                lvColors.Items.Add(none);
            }
            lvColors.EndUpdate();
        }

        // 고른 줄의 색을 바꾸는 견본 메뉴
        void ShowPalette(Control under)
        {
            List<string> sel = new List<string>();
            foreach (ListViewItem it in lvColors.SelectedItems) if (it.Tag is string) sel.Add((string)it.Tag);
            if (sel.Count == 0) return;
            ContextMenuStrip m = Ui.NewMenu();
            for (int i = 0; i < FolderColors.Palette.Length; i++)
            {
                Color c = FolderColors.Palette[i];
                m.Items.Add(FolderColors.Names[i], FolderColors.Swatch(c, Ui.S(16)), delegate { foreach (string k in sel) colors[k] = c; FillColors(sel[0]); });
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("다른 색...", null, delegate
            {
                Color c = FolderColors.Pick(this, colors[sel[0]]);
                if (c.IsEmpty) return;
                foreach (string k in sel) colors[k] = c;
                FillColors(sel[0]);
            });
            m.Closed += delegate { BeginInvoke((MethodInvoker)delegate { m.Dispose(); }); };
            m.Show(under, new Point(0, under.Height));
        }

        TabPage Page(string title)
        {
            TabPage p = new TabPage(title);
            p.UseVisualStyleBackColor = true;
            tabs.TabPages.Add(p);
            return p;
        }

        static Label Lbl(Control parent, string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = false;
            l.SetBounds(x, y, w, Ui.S(22));
            parent.Controls.Add(l);
            return l;
        }

        static NumericUpDown Num(Control parent, decimal min, decimal max, decimal inc, int decimals, decimal value, int x, int y, int w)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max; n.Increment = inc; n.DecimalPlaces = decimals;
            n.Value = Math.Max(min, Math.Min(max, value));
            n.SetBounds(x, y, w, Ui.S(24));
            parent.Controls.Add(n);
            return n;
        }

        static CheckBox Check(Control parent, string text, bool value, ref int y)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.Checked = value;
            c.AutoSize = false;
            c.SetBounds(Ui.S(14), y, Ui.S(490), Ui.S(24));
            parent.Controls.Add(c);
            y += Ui.S(28);
            return c;
        }
    }
}
