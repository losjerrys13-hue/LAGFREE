using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LagFree
{
    public class AddGameDialog : Form
    {
        public GameEntry ResultGame { get; private set; }

        private TextBox _txtName;
        private TextBox _txtProcess;
        private TextBox _txtExePath;
        private ComboBox _cmbRoute;
        private ComboBox _cmbRegion;
        private CheckBox _chkAuto;
        private readonly List<RouteProfile> _routes;
        private readonly List<RegionTarget> _regions;
        private readonly GameEntry _editing;

        public AddGameDialog(List<RouteProfile> routes, List<RegionTarget> regions, GameEntry existing)
        {
            _routes = routes;
            _regions = regions;
            _editing = existing;

            Text = existing == null ? "Adicionar Jogo — LAGFREE" : "Editar Jogo — LAGFREE";
            Size = new Size(510, 420);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgMain;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI", 9.5f);

            BuildUI();
            if (existing != null) LoadExisting(existing);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        private void BuildUI()
        {
            int y = 18;
            Label hdr = new Label();
            hdr.Text = _editing == null ? "Configurar Novo Jogo" : "Editar Configuração do Jogo";
            hdr.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            hdr.ForeColor = Theme.TextPrimary;
            hdr.Location = new Point(22, y);
            hdr.Size = new Size(450, 28);
            Controls.Add(hdr);
            y += 38;

            AddLabel("Nome do Jogo", 22, y);
            _txtName = CreateDarkTextBox(22, y + 20, 450);
            Controls.Add(_txtName);
            y += 58;

            AddLabel("Executável / Processo (sem .exe ou selecione abaixo)", 22, y);
            _txtProcess = CreateDarkTextBox(22, y + 20, 240);
            Controls.Add(_txtProcess);

            NeonButton btnBrowse = new NeonButton();
            btnBrowse.Text = "Procurar .exe";
            btnBrowse.Location = new Point(270, y + 18);
            btnBrowse.Size = new Size(96, 30);
            btnBrowse.IsOutlined = true;
            btnBrowse.FillColor = Theme.BgCard;
            btnBrowse.BorderColor = Theme.AccentCyan;
            btnBrowse.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            btnBrowse.Click += BtnBrowse_Click;
            Controls.Add(btnBrowse);

            NeonButton btnPickProc = new NeonButton();
            btnPickProc.Text = "Aberto agora";
            btnPickProc.Location = new Point(372, y + 18);
            btnPickProc.Size = new Size(100, 30);
            btnPickProc.IsOutlined = true;
            btnPickProc.FillColor = Theme.BgCard;
            btnPickProc.BorderColor = Theme.AccentGreen;
            btnPickProc.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            btnPickProc.Click += BtnPickProc_Click;
            Controls.Add(btnPickProc);
            y += 58;

            AddLabel("Caminho do .exe (opcional — para abrir direto pelo LAGFREE)", 22, y);
            _txtExePath = CreateDarkTextBox(22, y + 20, 450);
            Controls.Add(_txtExePath);
            y += 58;

            AddLabel("Perfil de Rota WireGuard", 22, y);
            _cmbRoute = CreateDarkCombo(22, y + 20, 450);
            for (int i = 0; i < _routes.Count; i++) _cmbRoute.Items.Add(_routes[i]);
            if (_cmbRoute.Items.Count > 0) _cmbRoute.SelectedIndex = 0;
            Controls.Add(_cmbRoute);
            y += 58;

            AddLabel("Região de Monitoramento em Tempo Real", 22, y);
            _cmbRegion = CreateDarkCombo(22, y + 20, 260);
            for (int i = 0; i < _regions.Count; i++) _cmbRegion.Items.Add(_regions[i]);
            if (_cmbRegion.Items.Count > 0) _cmbRegion.SelectedIndex = 0;
            Controls.Add(_cmbRegion);

            _chkAuto = new CheckBox();
            _chkAuto.Text = "Auto-ativar ao abrir";
            _chkAuto.Checked = true;
            _chkAuto.ForeColor = Theme.TextPrimary;
            _chkAuto.Location = new Point(298, y + 23);
            _chkAuto.Size = new Size(175, 24);
            Controls.Add(_chkAuto);
            y += 62;

            NeonButton btnCancel = new NeonButton();
            btnCancel.Text = "Cancelar";
            btnCancel.IsOutlined = true;
            btnCancel.FillColor = Theme.BgCard;
            btnCancel.BorderColor = Theme.BorderBright;
            btnCancel.Location = new Point(252, y);
            btnCancel.Size = new Size(104, 36);
            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnCancel);

            NeonButton btnSave = new NeonButton();
            btnSave.Text = "Salvar Jogo";
            btnSave.FillColor = Theme.AccentGreenDark;
            btnSave.HoverColor = Theme.AccentGreen;
            btnSave.BorderColor = Theme.AccentGreen;
            btnSave.TextColor = Color.FromArgb(10, 14, 18);
            btnSave.Location = new Point(366, y);
            btnSave.Size = new Size(106, 36);
            btnSave.Click += BtnSave_Click;
            Controls.Add(btnSave);
        }

        private void LoadExisting(GameEntry g)
        {
            _txtName.Text = g.Name;
            _txtProcess.Text = g.ProcessName;
            _txtExePath.Text = g.ExePath;
            _chkAuto.Checked = g.AutoActivate;

            for (int i = 0; i < _routes.Count; i++)
            {
                if (string.Equals(_routes[i].FileName, g.RouteFile, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbRoute.SelectedIndex = i;
                    break;
                }
            }
            for (int i = 0; i < _regions.Count; i++)
            {
                if (string.Equals(_regions[i].Id, g.RegionId, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbRegion.SelectedIndex = i;
                    break;
                }
            }
        }

        private void AddLabel(string text, int x, int y)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.ForeColor = Theme.TextSecondary;
            lbl.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lbl.Location = new Point(x, y);
            lbl.Size = new Size(450, 18);
            Controls.Add(lbl);
        }

        private TextBox CreateDarkTextBox(int x, int y, int w)
        {
            TextBox tb = new TextBox();
            tb.Location = new Point(x, y);
            tb.Size = new Size(w, 27);
            tb.BackColor = Theme.BgInput;
            tb.ForeColor = Theme.TextPrimary;
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.Font = new Font("Segoe UI", 9.5f);
            return tb;
        }

        private ComboBox CreateDarkCombo(int x, int y, int w)
        {
            ComboBox cb = new ComboBox();
            cb.Location = new Point(x, y);
            cb.Size = new Size(w, 28);
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.BackColor = Theme.BgInput;
            cb.ForeColor = Theme.TextPrimary;
            cb.FlatStyle = FlatStyle.Flat;
            return cb;
        }

        private void BtnBrowse_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Selecione o executável (.exe) do jogo";
                ofd.Filter = "Executáveis (*.exe)|*.exe|Todos os arquivos (*.*)|*.*";
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    _txtExePath.Text = ofd.FileName;
                    _txtProcess.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
                    if (string.IsNullOrWhiteSpace(_txtName.Text))
                    {
                        DirectoryInfo parent = Directory.GetParent(ofd.FileName);
                        _txtName.Text = parent != null ? parent.Name : Path.GetFileNameWithoutExtension(ofd.FileName);
                    }
                }
            }
        }

        private void BtnPickProc_Click(object sender, EventArgs e)
        {
            Form picker = new Form();
            picker.Text = "Selecionar Processo em Execução";
            picker.Size = new Size(420, 420);
            picker.StartPosition = FormStartPosition.CenterParent;
            picker.FormBorderStyle = FormBorderStyle.FixedDialog;
            picker.MaximizeBox = false;
            picker.MinimizeBox = false;
            picker.BackColor = Theme.BgMain;
            picker.ForeColor = Theme.TextPrimary;
            Theme.ApplyDarkTitleBar(picker.Handle);

            ListBox lb = new ListBox();
            lb.Dock = DockStyle.Fill;
            lb.BackColor = Theme.BgCard;
            lb.ForeColor = Theme.TextPrimary;
            lb.BorderStyle = BorderStyle.None;
            lb.Font = new Font("Segoe UI", 9.5f);

            List<string> procNames = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Process[] procs = Process.GetProcesses();
            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    if (procs[i].MainWindowHandle != IntPtr.Zero && !seen.Contains(procs[i].ProcessName))
                    {
                        seen.Add(procs[i].ProcessName);
                        procNames.Add(procs[i].ProcessName + "   (" + procs[i].MainWindowTitle + ")");
                    }
                }
                catch { }
                finally { procs[i].Dispose(); }
            }
            procNames.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < procNames.Count; i++) lb.Items.Add(procNames[i]);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 50;
            bottom.BackColor = Theme.BgSidebar;

            NeonButton ok = new NeonButton();
            ok.Text = "Usar Selecionado";
            ok.Size = new Size(150, 32);
            ok.Location = new Point(248, 9);
            ok.FillColor = Theme.AccentGreenDark;
            ok.HoverColor = Theme.AccentGreen;
            ok.TextColor = Color.FromArgb(10, 14, 18);
            ok.Click += delegate
            {
                if (lb.SelectedItem != null)
                {
                    string item = lb.SelectedItem.ToString();
                    int idx = item.IndexOf("   (");
                    string pName = idx > 0 ? item.Substring(0, idx).Trim() : item.Trim();
                    _txtProcess.Text = pName;
                    if (string.IsNullOrWhiteSpace(_txtName.Text)) _txtName.Text = pName;
                    picker.DialogResult = DialogResult.OK;
                }
                picker.Close();
            };
            bottom.Controls.Add(ok);
            picker.Controls.Add(lb);
            picker.Controls.Add(bottom);

            picker.ShowDialog(this);
            picker.Dispose();
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            string name = _txtName.Text.Trim();
            string proc = _txtProcess.Text.Trim();
            if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                proc = proc.Substring(0, proc.Length - 4);

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(proc))
            {
                MessageBox.Show(this, "Preencha pelo menos o Nome do Jogo e o Processo (.exe).", "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            GameEntry g = _editing != null ? _editing : new GameEntry();
            g.Name = name;
            g.ProcessName = proc;
            g.ExePath = _txtExePath.Text.Trim();
            g.AutoActivate = _chkAuto.Checked;
            if (_cmbRoute.SelectedItem is RouteProfile)
                g.RouteFile = ((RouteProfile)_cmbRoute.SelectedItem).FileName;
            if (_cmbRegion.SelectedItem is RegionTarget)
                g.RegionId = ((RegionTarget)_cmbRegion.SelectedItem).Id;

            ResultGame = g;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
