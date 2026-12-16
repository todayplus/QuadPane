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

    // 즐겨찾기 정리: 순서 바꾸기·이름 바꾸기·삭제
    class FavoritesDialog : Form
    {
        readonly ListView list;

        public FavoritesDialog()
        {
            Text = "즐겨찾기 정리";
            Font = Ui.Font;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            ClientSize = new Size(Ui.S(640), Ui.S(380));
            MinimumSize = new Size(Ui.S(480), Ui.S(300));

            list = new ListView();
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.Columns.Add("이름", Ui.S(170));
            list.Columns.Add("경로", Ui.S(330));
            list.Dock = DockStyle.Fill;

            FlowLayoutPanel side = new FlowLayoutPanel();
            side.Dock = DockStyle.Right;
            side.Width = Ui.S(118);
            side.FlowDirection = FlowDirection.TopDown;
            side.Padding = new Padding(Ui.S(8));
            Button up = Btn("위로", delegate { MoveItem(-1); });
            Button down = Btn("아래로", delegate { MoveItem(1); });
            Button ren = Btn("이름 바꾸기", delegate { Rename(); });
            Button del = Btn("삭제", delegate { Delete(); });
            Button close = Btn("닫기", delegate { Close(); });
            close.Margin = new Padding(0, Ui.S(24), 0, 0);
            side.Controls.AddRange(new Control[] { up, down, ren, del, close });
            CancelButton = close;

            Controls.Add(list);
            Controls.Add(side);
            Fill(0);
            list.DoubleClick += delegate { Rename(); };
        }

        Button Btn(string t, EventHandler h)
        {
            Button b = new Button();
            b.Text = t;
            b.Size = new Size(Ui.S(100), Ui.S(30));
            b.Click += h;
            return b;
        }

        void Fill(int select)
        {
            list.Items.Clear();
            foreach (Favorite f in AppSettings.Favorites) list.Items.Add(new ListViewItem(new string[] { f.Name, f.Path }));
            if (select >= 0 && select < list.Items.Count) { list.Items[select].Selected = true; list.Items[select].Focused = true; }
        }

        int Sel { get { return list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1; } }

        void MoveItem(int d)
        {
            int i = Sel, j = i + d;
            if (i < 0 || j < 0 || j >= AppSettings.Favorites.Count) return;
            Favorite f = AppSettings.Favorites[i];
            AppSettings.Favorites.RemoveAt(i);
            AppSettings.Favorites.Insert(j, f);
            Fill(j);
            list.Focus();
        }

        void Rename()
        {
            int i = Sel;
            if (i < 0) return;
            string n = InputBox.Show(this, "이름 바꾸기", "표시할 이름:", AppSettings.Favorites[i].Name);
            if (n == null || n.Trim().Length == 0) return;
            AppSettings.Favorites[i].Name = n.Trim();
            Fill(i);
        }

        void Delete()
        {
            int i = Sel;
            if (i < 0) return;
            AppSettings.Favorites.RemoveAt(i);
            Fill(Math.Min(i, AppSettings.Favorites.Count - 1));
        }
    }

    class SettingsDialog : Form
    {
        readonly CheckBox cRestore, cHidden, cSystem, cHandlers, cNewSame, cLink;
        readonly NumericUpDown nDelay;

        public SettingsDialog()
        {
            Text = "설정";
            Font = Ui.Font;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Ui.S(470), Ui.S(330));

            int y = Ui.S(16);
            cRestore = Check("시작할 때 지난번 탭과 창 배치 그대로 열기", AppSettings.RestoreTabs, ref y);
            cNewSame = Check("새 탭은 지금 폴더로 열기 (끄면 '내 PC'로 열기)", AppSettings.NewTabSame, ref y);
            cLink = Check("4창에서 가로 분할선을 왼쪽·오른쪽 함께 움직이기", AppSettings.LinkSplitters, ref y);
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

            Button ok = new Button(); ok.Text = "확인"; ok.DialogResult = DialogResult.OK; ok.SetBounds(Ui.S(282), Ui.S(286), Ui.S(84), Ui.S(30));
            Button cancel = new Button(); cancel.Text = "취소"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(Ui.S(372), Ui.S(286), Ui.S(84), Ui.S(30));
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
