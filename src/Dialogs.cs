using System;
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
        readonly CheckBox cRestore, cHidden, cSystem, cHandlers, cNewSame, cLink, cViewAll;
        readonly ComboBox cbView;
        public bool ApplyViewToAll { get { return cViewAll.Checked; } }
        readonly NumericUpDown nDelay, nDepth;
        readonly TextBox tRoots;

        public SettingsDialog()
        {
            Text = "설정";
            Font = Ui.Font;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Ui.S(520), Ui.S(500));

            int y = Ui.S(16);
            cRestore = Check("시작할 때 지난번 탭과 창 배치 그대로 열기", AppSettings.RestoreTabs, ref y);
            cNewSame = Check("새 탭은 지금 폴더로 열기 (끄면 '내 PC'로 열기)", AppSettings.NewTabSame, ref y);
            cLink = Check("4창에서 가로 분할선을 왼쪽·오른쪽 함께 움직이기", AppSettings.LinkSplitters, ref y);
            Label lv = new Label(); lv.Text = "새 탭 보기 방식:"; lv.SetBounds(Ui.S(18), y + Ui.S(4), Ui.S(120), Ui.S(22));
            cbView = new ComboBox(); cbView.DropDownStyle = ComboBoxStyle.DropDownList;
            cbView.Items.AddRange(new object[] { "자세히", "큰 아이콘", "목록", "미리 보기 그림 (썸네일)" });
            cbView.SelectedIndex = Math.Max(0, Math.Min(3, AppSettings.DefaultView));
            cbView.SetBounds(Ui.S(140), y, Ui.S(170), Ui.S(24));
            cViewAll = new CheckBox(); cViewAll.Text = "열린 탭에도 적용"; cViewAll.SetBounds(Ui.S(322), y + Ui.S(1), Ui.S(180), Ui.S(24));
            Controls.Add(lv); Controls.Add(cbView); Controls.Add(cViewAll);
            y += Ui.S(32);
            y += Ui.S(8);
            cHidden = Check("숨김 파일 표시", AppSettings.ShowHidden, ref y);
            cSystem = Check("보호된 운영 체제 파일도 표시 (권장하지 않음)", AppSettings.ShowSystem, ref y);
            y += Ui.S(8);
            cHandlers = Check("윈도우 미리보기 처리기 사용 (워드·엑셀·한글·PDF 등)", AppSettings.UseHandlers, ref y);
            Label ld = new Label();
            ld.Text = "파일을 고른 뒤 미리보기까지 기다리는 시간 (밀리초):";
            ld.SetBounds(Ui.S(18), y + Ui.S(4), Ui.S(330), Ui.S(22));
            nDelay = new NumericUpDown();
            nDelay.Minimum = 50; nDelay.Maximum = 3000; nDelay.Increment = 50;
            nDelay.Value = Math.Max(50, Math.Min(3000, AppSettings.PreviewDelay));
            nDelay.SetBounds(Ui.S(354), y, Ui.S(90), Ui.S(24));
            Controls.Add(ld); Controls.Add(nDelay);
            y += Ui.S(40);
            Label lr = new Label();
            lr.Text = "사건 폴더 기준 위치 (한 줄에 하나) — 주소줄에 사건번호·폴더 이름 일부를 넣으면 여기서 찾습니다";
            lr.SetBounds(Ui.S(18), y, Ui.S(490), Ui.S(22));
            Controls.Add(lr);
            y += Ui.S(24);
            tRoots = new TextBox();
            tRoots.Multiline = true; tRoots.ScrollBars = ScrollBars.Vertical; tRoots.AcceptsReturn = true;
            tRoots.Text = string.Join("\r\n", AppSettings.CaseRoots.ToArray());
            tRoots.SetBounds(Ui.S(18), y, Ui.S(390), Ui.S(84));
            Controls.Add(tRoots);
            Button add = new Button(); add.Text = "폴더 추가..."; add.SetBounds(Ui.S(414), y, Ui.S(90), Ui.S(28));
            add.Click += delegate
            {
                string p = F.PickFolder(this, null);
                if (p == null) return;
                tRoots.Text = (tRoots.Text.TrimEnd() + "\r\n" + p).Trim();
            };
            Controls.Add(add);
            y += Ui.S(92);
            Label ldp = new Label(); ldp.Text = "찾을 하위 폴더 깊이 (기준 위치 아래 몇 단계까지):"; ldp.SetBounds(Ui.S(18), y + Ui.S(3), Ui.S(330), Ui.S(22));
            nDepth = new NumericUpDown(); nDepth.Minimum = 1; nDepth.Maximum = 6; nDepth.Value = Math.Max(1, Math.Min(6, AppSettings.CaseDepth));
            nDepth.SetBounds(Ui.S(354), y, Ui.S(60), Ui.S(24));
            Controls.Add(ldp); Controls.Add(nDepth);
            y += Ui.S(44);

            Button ok = new Button(); ok.Text = "확인"; ok.DialogResult = DialogResult.OK; ok.SetBounds(Ui.S(330), y, Ui.S(84), Ui.S(30));
            Button cancel = new Button(); cancel.Text = "취소"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(Ui.S(420), y, Ui.S(84), Ui.S(30));
            ClientSize = new Size(Ui.S(520), y + Ui.S(44));
            Controls.Add(ok); Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            ok.Click += delegate
            {
                AppSettings.RestoreTabs = cRestore.Checked;
                AppSettings.NewTabSame = cNewSame.Checked;
                AppSettings.LinkSplitters = cLink.Checked;
                AppSettings.ShowHidden = cHidden.Checked;
                AppSettings.ShowSystem = cSystem.Checked;
                AppSettings.UseHandlers = cHandlers.Checked;
                AppSettings.PreviewDelay = (int)nDelay.Value;
                AppSettings.DefaultView = Math.Max(0, cbView.SelectedIndex);
                AppSettings.CaseDepth = (int)nDepth.Value;
                AppSettings.CaseRoots.Clear();
                foreach (string line in tRoots.Lines)
                {
                    string r = line.Trim().Trim('"');
                    if (r.Length > 0 && !AppSettings.CaseRoots.Contains(r)) AppSettings.CaseRoots.Add(r);
                }
            };
        }

        CheckBox Check(string text, bool value, ref int y)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.Checked = value;
            c.AutoSize = false;
            c.SetBounds(Ui.S(18), y, Ui.S(440), Ui.S(24));
            Controls.Add(c);
            y += Ui.S(28);
            return c;
        }
    }
}
