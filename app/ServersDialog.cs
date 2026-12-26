using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LagFree
{
    public class ServersDialog : Form
    {
        private class ServerRowItem
        {
            public bool IsCustom;
            public string FilePath;
            public string Title;
            public string Subtitle;
            public string Badge;
        }

        private readonly string _baseDir;
        private readonly string _serversDir;
        private ListBox _lstServers;
        private Label _lblSummary;
        private NeonButton _btnRemove;

        public bool ServersChanged { get; private set; }

        public ServersDialog(string baseDir)
        {
            _baseDir = baseDir;
            _serversDir = SmartRouter.GetCustomServersDir(baseDir);
            ServersChanged = false;

            Text = "Servidores de Rota — LAGFREE";
            Size = new Size(580, 500);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgMain;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI", 9.5f);

            BuildUI();
            ReloadList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        private void BuildUI()
        {
            Label lblTitle = new Label();
            lblTitle.Text = "Gerenciar Servidores de Rota";
            lblTitle.Font = new Font("Segoe UI", 13.5f, FontStyle.Bold);
            lblTitle.ForeColor = Theme.TextPrimary;
            lblTitle.Location = new Point(22, 16);
            lblTitle.Size = new Size(520, 28);
            Controls.Add(lblTitle);

            Label lblDesc = new Label();
            lblDesc.Text = "O LAGFREE testa automaticamente os 21 endpoints Cloudflare WARP (3 sub-redes, 6 portas UDP) + qualquer arquivo WireGuard .conf importado (ProtonVPN, Oracle Cloud VPS, Mullvad ou VPN própria) e escolhe o menor ping para cada uma das 8 regiões.";
            lblDesc.Font = new Font("Segoe UI", 8.3f, FontStyle.Regular);
            lblDesc.ForeColor = Theme.TextSecondary;
            lblDesc.Location = new Point(22, 46);
            lblDesc.Size = new Size(520, 42);
            Controls.Add(lblDesc);

            _lblSummary = new Label();
            _lblSummary.Text = "";
            _lblSummary.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _lblSummary.ForeColor = Theme.AccentCyan;
            _lblSummary.Location = new Point(22, 92);
            _lblSummary.Size = new Size(520, 20);
            Controls.Add(_lblSummary);

            _lstServers = new ListBox();
            _lstServers.Location = new Point(22, 118);
            _lstServers.Size = new Size(520, 276);
            _lstServers.BackColor = Theme.BgCard;
            _lstServers.ForeColor = Theme.TextPrimary;
            _lstServers.BorderStyle = BorderStyle.FixedSingle;
            _lstServers.DrawMode = DrawMode.OwnerDrawFixed;
            _lstServers.ItemHeight = 42;
            _lstServers.DrawItem += LstServers_DrawItem;
            _lstServers.SelectedIndexChanged += LstServers_SelectedIndexChanged;
            Controls.Add(_lstServers);

            NeonButton btnImport = new NeonButton();
            btnImport.Text = "+ Importar .conf (VPN / VPS)";
            btnImport.FillColor = Theme.AccentGreenDark;
            btnImport.HoverColor = Theme.AccentGreen;
            btnImport.BorderColor = Theme.AccentGreen;
            btnImport.TextColor = Color.FromArgb(10, 14, 18);
            btnImport.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnImport.Location = new Point(22, 408);
            btnImport.Size = new Size(204, 36);
            btnImport.Click += BtnImport_Click;
            Controls.Add(btnImport);

            _btnRemove = new NeonButton();
            _btnRemove.Text = "Remover Custom";
            _btnRemove.IsOutlined = true;
            _btnRemove.FillColor = Theme.BgCard;
            _btnRemove.BorderColor = Theme.AccentRedDark;
            _btnRemove.TextColor = Color.FromArgb(255, 130, 146);
            _btnRemove.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
            _btnRemove.Location = new Point(234, 408);
            _btnRemove.Size = new Size(120, 36);
            _btnRemove.Enabled = false;
            _btnRemove.Click += BtnRemove_Click;
            Controls.Add(_btnRemove);

            NeonButton btnOpenFolder = new NeonButton();
            btnOpenFolder.Text = "Abrir Pasta";
            btnOpenFolder.IsOutlined = true;
            btnOpenFolder.FillColor = Theme.BgCard;
            btnOpenFolder.BorderColor = Theme.BorderBright;
            btnOpenFolder.TextColor = Theme.TextSecondary;
            btnOpenFolder.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
            btnOpenFolder.Location = new Point(362, 408);
            btnOpenFolder.Size = new Size(92, 36);
            btnOpenFolder.Click += BtnOpenFolder_Click;
            Controls.Add(btnOpenFolder);

            NeonButton btnClose = new NeonButton();
            btnClose.Text = "Fechar";
            btnClose.IsOutlined = true;
            btnClose.FillColor = Theme.BgCard;
            btnClose.BorderColor = Theme.AccentCyan;
            btnClose.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
            btnClose.Location = new Point(462, 408);
            btnClose.Size = new Size(80, 36);
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);
        }

        private void ReloadList()
        {
            _lstServers.BeginUpdate();
            _lstServers.Items.Clear();

            List<CustomServerEntry> custom = SmartRouter.LoadCustomServers(_baseDir);
            for (int i = 0; i < custom.Count; i++)
            {
                CustomServerEntry cs = custom[i];
                ServerRowItem row = new ServerRowItem();
                row.IsCustom = true;
                row.FilePath = cs.FilePath;
                row.Title = cs.Name;
                row.Subtitle = cs.EndpointHost + ":" + cs.EndpointPort + "  •  " + cs.FileName;
                row.Badge = "CUSTOM";
                _lstServers.Items.Add(row);
            }

            for (int i = 0; i < SmartRouter.CandidateEndpoints.Length; i++)
            {
                string ep = SmartRouter.CandidateEndpoints[i];
                ServerRowItem row = new ServerRowItem();
                row.IsCustom = false;
                row.FilePath = "";
                row.Title = ep;
                row.Subtitle = "Cloudflare WARP Anycast (PoP GRU • peering dinâmico)";
                row.Badge = "WARP";
                _lstServers.Items.Add(row);
            }

            _lstServers.EndUpdate();

            int warpCount = SmartRouter.CandidateEndpoints.Length;
            _lblSummary.Text = string.Format("Total ativo no pool: {0} servidores ({1} WARP + {2} customizados)",
                warpCount + custom.Count, warpCount, custom.Count);
            UpdateRemoveButtonState();
        }

        private void UpdateRemoveButtonState()
        {
            ServerRowItem sel = _lstServers.SelectedItem as ServerRowItem;
            _btnRemove.Enabled = (sel != null && sel.IsCustom);
        }

        private void LstServers_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateRemoveButtonState();
        }

        private void LstServers_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _lstServers.Items.Count) return;
            ServerRowItem row = (ServerRowItem)_lstServers.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

            Graphics gfx = e.Graphics;
            gfx.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4);

            Color bg = selected ? Color.FromArgb(35, 42, 60) : Theme.BgCard;
            using (SolidBrush br = new SolidBrush(bg))
                gfx.FillRectangle(br, r);

            if (selected)
            {
                using (Pen p = new Pen(row.IsCustom ? Theme.AccentGreen : Theme.AccentCyan, 1f))
                    gfx.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            }

            Rectangle badgeRect = new Rectangle(r.X + 8, r.Y + 10, 62, 18);
            Color badgeBg = row.IsCustom ? Color.FromArgb(45, 0, 229, 160) : Color.FromArgb(40, 0, 200, 255);
            Color badgeFg = row.IsCustom ? Theme.AccentGreen : Theme.AccentCyan;
            using (System.Drawing.Drawing2D.GraphicsPath bp = Theme.CreateRoundedRect(badgeRect, 4))
            using (SolidBrush bb = new SolidBrush(badgeBg))
                gfx.FillPath(bb, bp);
            using (Font fB = new Font("Segoe UI", 6.8f, FontStyle.Bold))
                TextRenderer.DrawText(gfx, row.Badge, fB, badgeRect, badgeFg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            using (Font fTitle = new Font("Segoe UI", 9.2f, FontStyle.Bold))
            {
                Rectangle tRect = new Rectangle(r.X + 80, r.Y + 2, r.Width - 88, 19);
                TextRenderer.DrawText(gfx, row.Title, fTitle, tRect, Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            using (Font fSub = new Font("Segoe UI", 7.6f, FontStyle.Regular))
            {
                Rectangle sRect = new Rectangle(r.X + 80, r.Y + 20, r.Width - 88, 16);
                TextRenderer.DrawText(gfx, row.Subtitle, fSub, sRect, Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        private void BtnImport_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Importar servidor WireGuard (.conf)";
                ofd.Filter = "Configuração WireGuard (*.conf)|*.conf|Todos os arquivos (*.*)|*.*";
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) != DialogResult.OK) return;

                Directory.CreateDirectory(_serversDir);
                int imported = 0;
                List<string> errors = new List<string>();

                for (int i = 0; i < ofd.FileNames.Length; i++)
                {
                    string src = ofd.FileNames[i];
                    string fn = Path.GetFileName(src);
                    string err;
                    if (!NetworkEngine.ValidateConfForWireGuard(src, out err))
                    {
                        errors.Add(fn + ": " + err);
                        continue;
                    }

                    string dst = Path.Combine(_serversDir, fn);
                    try
                    {
                        File.Copy(src, dst, true);
                        imported++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add(fn + ": " + ex.Message);
                    }
                }

                if (imported > 0)
                {
                    ServersChanged = true;
                    IpFilterAndCidrHelper.LoadCustomServerIps(_baseDir);
                    ReloadList();
                }

                if (errors.Count > 0)
                {
                    MessageBox.Show(this,
                        "Alguns arquivos não puderam ser importados:\n\n" + string.Join("\n", errors.ToArray()),
                        "Importação — LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else if (imported > 0)
                {
                    MessageBox.Show(this,
                        imported + " servidor(es) customizado(s) adicionado(s)!\n\nClique em 'Calibrar Auto' na tela principal para medir o ping deles contra todas as regiões.",
                        "Servidores — LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void BtnRemove_Click(object sender, EventArgs e)
        {
            ServerRowItem sel = _lstServers.SelectedItem as ServerRowItem;
            if (sel == null || !sel.IsCustom || string.IsNullOrEmpty(sel.FilePath)) return;

            if (MessageBox.Show(this, "Remover o servidor customizado '" + sel.Title + "'?", "LAGFREE", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            try
            {
                if (File.Exists(sel.FilePath)) File.Delete(sel.FilePath);
                ServersChanged = true;
                IpFilterAndCidrHelper.LoadCustomServerIps(_baseDir);
                ReloadList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Erro ao remover servidor: " + ex.Message, "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BtnOpenFolder_Click(object sender, EventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_serversDir);
                Process.Start("explorer.exe", _serversDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Erro ao abrir pasta: " + ex.Message, "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
