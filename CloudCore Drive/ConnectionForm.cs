namespace CloudCoreDrive;

internal sealed class ConnectionForm : Form
{
    private readonly ComboBox provider = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox letter = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox name = new() { MaxLength = 80 };
    private readonly TextBox endpoint = new();
    private readonly TextBox user = new();
    private readonly TextBox password = new() { UseSystemPasswordChar = true };
    private readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535, Value = 22 };
    private readonly TextBox hosts = new() { ReadOnly = true };
    private readonly TextBox hostPublicKey = new() { PlaceholderText = "Verified OpenSSH public key", MaxLength = 16384 };
    private readonly TextBox hostFingerprint = new() { PlaceholderText = "SHA256:… from your hosting provider", MaxLength = 100 };
    private readonly TextBox key = new() { ReadOnly = true };
    private readonly TextBox clientId = new();
    private readonly TextBox clientSecret = new() { UseSystemPasswordChar = true };
    private readonly LinkLabel googleHelp = new() { Text = "Create a Google OAuth desktop client", AutoSize = true };
    private readonly CheckBox readOnly = new() { Text = "Mount as read only", AutoSize = true };
    private readonly Label hint = new() { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(76, 96, 113) };
    private readonly TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(18) };
    private readonly Dictionary<Control, Control[]> rows = [];

    internal ConnectionForm(char[] letters)
    {
        Text = "Add a connection";
        ClientSize = new Size(554, 490);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Font;
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
        for (int i = 0; i < 15; i++)
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        Controls.Add(layout);

        AddRow(0, "Provider", provider);
        AddRow(1, "Connection name", name);
        AddRow(2, "Drive letter", letter);
        AddRow(3, "Server", endpoint);
        AddRow(4, "Port", port);
        AddRow(5, "Username", user);
        AddRow(6, "Password", password);
        AddRow(7, "Known hosts", hosts, BrowseButton(hosts));
        AddRow(8, "Private key", key, BrowseButton(key));
        AddRow(9, "Server public key", hostPublicKey);
        AddRow(10, "SSH fingerprint", hostFingerprint);
        AddRow(11, "OAuth client ID", clientId);
        AddRow(12, "OAuth client secret", clientSecret);
        layout.Controls.Add(readOnly, 1, 13);
        layout.SetColumnSpan(readOnly, 2);
        layout.Controls.Add(googleHelp, 1, 14);
        layout.SetColumnSpan(googleHelp, 2);
        layout.Controls.Add(hint, 0, 15);
        layout.SetColumnSpan(hint, 3);

        var save = new Button { Text = "Continue", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([save, cancel]);
        layout.Controls.Add(buttons, 0, 16);
        layout.SetColumnSpan(buttons, 3);
        AcceptButton = save;
        CancelButton = cancel;

        provider.Items.AddRange(Provider.All);
        letter.Items.AddRange(letters.Cast<object>().ToArray());
        letter.SelectedIndex = 0;
        provider.SelectedIndexChanged += (_, _) => UpdateProvider();
        provider.SelectedIndex = 0;
        googleHelp.LinkClicked += (_, _) => Brand.Open("https://rclone.org/drive/#making-your-own-client-id");
        save.Click += (_, _) => ValidateAndClose();

        string standardHosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".ssh", "known_hosts");
        if (File.Exists(standardHosts))
            hosts.Text = standardHosts;
    }

    private Provider ProviderChoice => (Provider)provider.SelectedItem!;
    internal Profile Profile => new(Guid.NewGuid(), name.Text.Trim().Length > 0 ? name.Text.Trim() : ProviderChoice.Name,
        ProviderChoice.Backend, (char)letter.SelectedItem!, readOnly.Checked);
    internal string Endpoint => endpoint.Text.Trim();
    internal string UserName => user.Text.Trim();
    internal string Password => password.Text;
    internal string KnownHosts => hosts.Text;
    internal string HostPublicKey => hostPublicKey.Text.Trim();
    internal string HostFingerprint => hostFingerprint.Text.Trim();
    internal string KeyFile => key.Text;
    internal int ServerPort => (int)port.Value;
    internal string ClientId => clientId.Text.Trim();
    internal string ClientSecret => clientSecret.Text.Trim();

    private void AddRow(int row, string text, Control field, Button? browse = null)
    {
        var label = new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        field.Dock = DockStyle.Fill;
        field.AccessibleName = text;
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(field, 1, row);
        rows[field] = browse is null ? [label, field] : [label, field, browse];
        if (browse is null)
            layout.SetColumnSpan(field, 2);
        else
            layout.Controls.Add(browse, 2, row);
    }

    private Button BrowseButton(TextBox target)
    {
        var button = new Button { Text = "Browse…" };
        button.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog { CheckFileExists = true };
            if (picker.ShowDialog(this) == DialogResult.OK)
                target.Text = picker.FileName;
        };
        return button;
    }

    private void UpdateProvider()
    {
        bool sftp = ProviderChoice.Backend == "sftp";
        bool webdav = ProviderChoice.Backend == "webdav";
        bool google = ProviderChoice.Backend == "drive";
        name.PlaceholderText = ProviderChoice.Name;
        rows[endpoint][0].Text = webdav ? "HTTPS URL" : "Server";
        layout.SuspendLayout();
        foreach (var field in new Control[] { endpoint, user, password, port, hosts, key, hostPublicKey, hostFingerprint,
            clientId, clientSecret })
        {
            bool visible = field == clientId || field == clientSecret ? google
                : sftp || (webdav && (field == endpoint || field == user || field == password));
            foreach (var control in rows[field])
                control.Visible = visible;
            int row = layout.GetRow(field);
            layout.RowStyles[row].Height = visible ? 30 : 0;
        }
        googleHelp.Visible = google;
        layout.RowStyles[14].Height = google ? 30 : 0;
        layout.ResumeLayout();

        hint.Text = sftp ? "Use the SSH fingerprint or public key from your hosting provider, or select a verified known_hosts file."
            : webdav ? "Use the full WebDAV URL, such as https://files.example.com/dav/."
            : google ? "Enable the Google Drive API on your Google Cloud project, then continue to sign in."
            : "Sign in in your browser and follow any remaining prompts in the rclone window.";
    }

    private void ValidateAndClose()
    {
        string? error = null;
        if (ProviderChoice.Backend == "drive" &&
            (!ClientId.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                ClientSecret.Length == 0 || ClientId.Any(char.IsWhiteSpace) || ClientSecret.Any(char.IsWhiteSpace) ||
                ClientId.Any(char.IsControl) || ClientSecret.Any(char.IsControl)))
            error = "Enter the client ID and secret for a Google OAuth Desktop app.";
        else if (ProviderChoice.Backend is "sftp" or "webdav" &&
            (UserName.Any(char.IsControl) || Endpoint.Any(char.IsControl)))
            error = "Remove control characters from the server and username fields.";
        else if (ProviderChoice.Backend == "sftp")
        {
            if (Uri.CheckHostName(Endpoint) == UriHostNameType.Unknown || UserName.Length == 0)
                error = "Enter the SFTP hostname or IP address and username.";
            else if (HostFingerprint.Length > 0 && !Engine.IsHostFingerprint(HostFingerprint))
                error = "Paste the server’s full SHA256 fingerprint from your hosting provider.";
            else if (HostFingerprint.Length == 0 && HostPublicKey.Length > 0 && Engine.ParseHostPublicKey(HostPublicKey) is null)
                error = "Paste the server’s OpenSSH public key, including its key type and base64 data.";
            else if (HostFingerprint.Length == 0 && HostPublicKey.Length == 0 && !File.Exists(KnownHosts))
                error = "Enter the server fingerprint or public key, or choose a verified known_hosts file.";
            else if ((Password.Length == 0) == (KeyFile.Length == 0))
                error = "Enter a password or choose an unencrypted SSH private key.";
        }
        else if (ProviderChoice.Backend == "webdav" &&
            (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            string.IsNullOrEmpty(url.Host) || url.UserInfo.Length != 0 || url.Fragment.Length != 0))
            error = "Enter an HTTPS WebDAV URL and use the separate credential fields.";

        if (error is not null)
            MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else
            DialogResult = DialogResult.OK;
    }
}
