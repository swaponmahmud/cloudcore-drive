namespace CloudCoreDrive;

internal sealed class DriveForm : Form
{
    private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details,
        FullRowSelect = true, MultiSelect = false, HideSelection = false, AccessibleName = "Storage connections" };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, AccessibleName = "Connection status" };
    private readonly Dictionary<Guid, DriveSession> sessions = [];
    private readonly List<Profile> profiles = [];
    private readonly Button add = ButtonFor("Add connection", true);
    private readonly Button mount = ButtonFor("Mount");
    private readonly Button disconnect = ButtonFor("Disconnect");
    private readonly Button explore = ButtonFor("Open in Explorer");
    private readonly Button remove = ButtonFor("Remove");
    private readonly System.Windows.Forms.Timer poll = new() { Interval = 1000 };
    private bool busy;
    private bool closing;

    internal DriveForm()
    {
        Text = Brand.Name;
        ClientSize = new Size(885, 482);
        MinimumSize = new Size(740, 410);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 248, 250);
        ForeColor = Color.FromArgb(23, 40, 57);
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1 };
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 87));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown };
        title.Controls.Add(new Label { Text = Brand.Name, AutoSize = true, Margin = new Padding(0),
            Font = new Font("Segoe UI", 24, FontStyle.Bold) });
        title.Controls.Add(new Label { Text = "Connect cloud and network storage to Windows File Explorer.",
            AutoSize = true, Margin = new Padding(2, 4, 0, 0), ForeColor = Color.FromArgb(76, 96, 113) });
        var about = ButtonFor("About");
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(about, 1, 0);
        page.Controls.Add(header, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        actions.Controls.AddRange([add, mount, disconnect, explore, remove]);
        page.Controls.Add(actions, 0, 1);
        list.Columns.Add("Connection", 222);
        list.Columns.Add("Provider", 145);
        list.Columns.Add("Drive", 65);
        list.Columns.Add("Access", 120);
        list.Columns.Add("Status", 150);
        page.Controls.Add(list, 0, 2);
        page.Controls.Add(status, 0, 3);
        Controls.Add(page);

        about.Click += (_, _) => { using var form = new AboutForm(); form.ShowDialog(this); };
        add.Click += async (_, _) => await RunAsync(AddAsync);
        mount.Click += async (_, _) => await RunAsync(MountAsync);
        disconnect.Click += async (_, _) => await RunAsync(DisconnectAsync);
        explore.Click += async (_, _) => await RunAsync(OpenAsync);
        remove.Click += async (_, _) => await RunAsync(RemoveAsync);
        list.DoubleClick += async (_, _) => await RunAsync(Connected ? OpenAsync : MountAsync);
        list.SelectedIndexChanged += (_, _) => UpdateActions();
        Shown += async (_, _) => await RunAsync(() =>
        {
            profiles.AddRange(Profile.Load());
            RefreshList();
            status.Text = profiles.Count == 0 ? "Add a connection to get started." : "Select a connection to mount.";
            poll.Start();
            return Task.CompletedTask;
        });
        poll.Tick += (_, _) =>
        {
            if (busy)
                return;
            foreach (var entry in sessions.Where(item => !item.Value.IsRunning).ToArray())
            {
                entry.Value.Dispose();
                sessions.Remove(entry.Key);
                RefreshList();
                status.Text = "A drive stopped. Mount it again to resume any queued uploads.";
            }
        };
        FormClosing += OnClosing;
        FormClosed += (_, _) => poll.Dispose();
        UpdateActions();
    }

    private static Button ButtonFor(string text, bool primary = false)
    {
        var button = new Button { Text = text, AutoSize = true, Height = 34, Padding = new Padding(10, 0, 10, 0),
            Margin = new Padding(0, 3, 8, 0), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Color.FromArgb(21, 86, 97) : Color.White,
            ForeColor = primary ? Color.White : Color.FromArgb(23, 40, 57) };
        button.FlatAppearance.BorderColor = Color.FromArgb(180, 201, 207);
        return button;
    }

    private Profile? Selected => list.SelectedItems.Count == 0 ? null : (Profile?)list.SelectedItems[0].Tag;
    private bool Connected => Selected is { } profile && sessions.ContainsKey(profile.Id);

    private void UpdateActions()
    {
        add.Enabled = !busy;
        mount.Enabled = remove.Enabled = !busy && Selected is not null && !Connected;
        disconnect.Enabled = explore.Enabled = !busy && Connected;
    }

    private void RefreshList(Guid? focus = null)
    {
        focus ??= Selected?.Id;
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var profile in profiles)
        {
            var item = new ListViewItem([profile.Name, profile.ProviderName, profile.MountPoint,
                profile.ReadOnly ? "Read only" : "Read and write",
                sessions.ContainsKey(profile.Id) ? "Mounted" : "Disconnected"]) { Tag = profile };
            list.Items.Add(item);
            item.Selected = focus == profile.Id;
        }

        list.EndUpdate();
        UpdateActions();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy)
            return;
        busy = true;
        UpdateActions();
        try { await action(); }
        catch (Exception error)
        {
            status.Text = "The operation needs attention.";
            MessageBox.Show(this, error.Message, Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
                UpdateActions();
        }
    }

    private async Task AddAsync()
    {
        var occupied = DriveInfo.GetDrives().Select(drive => drive.Name[0]).ToHashSet();
        occupied.UnionWith(profiles.Select(profile => profile.Letter));
        var letters = Enumerable.Range('D', 'Z' - 'D' + 1).Select(code => (char)code)
            .Where(letter => !occupied.Contains(letter)).Reverse().ToArray();
        if (letters.Length == 0)
            throw new IOException("All drive letters from D through Z are assigned.");

        using var form = new ConnectionForm(letters);
        while (form.ShowDialog(this) == DialogResult.OK)
        {
            var profile = form.Profile;
            status.Text = profile.Backend is "drive" or "onedrive" or "dropbox"
                ? "Complete browser sign-in and any prompts in the rclone window."
                : "Checking the server connection…";
            try
            {
                await Engine.ConfigureAsync(profile, form.Endpoint, form.UserName, form.Password,
                    form.KnownHosts, form.KeyFile, form.ServerPort, form.ClientId, form.ClientSecret,
                    form.HostPublicKey, form.HostFingerprint);
            }
            catch (Exception error)
            {
                if (Directory.Exists(profile.DirectoryPath))
                    Directory.Delete(profile.DirectoryPath, recursive: true);

                if (error is not SftpHostTrustException && (profile.Backend != "sftp"
                    || !error.Message.Contains("knownhosts: key ", StringComparison.Ordinal)))
                    throw;

                string detail = error is SftpHostTrustException ? error.Message
                    : error.Message.Contains("key mismatch", StringComparison.Ordinal)
                    ? "The server presented a different SSH key. Confirm the change with your server administrator before updating the key."
                    : "The selected trust data does not contain the server’s SSH key for this address and port. Enter the SHA256 SSH fingerprint from your hosting provider, paste the verified server public key, or choose a matching known_hosts file.";
                MessageBox.Show(this, detail, Brand.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                continue;
            }

            profiles.Add(profile);
            RefreshList(profile.Id);
            status.Text = $"{profile.Name} is ready to mount.";
            return;
        }

        status.Text = "Connection setup canceled.";
    }

    private async Task MountAsync()
    {
        if (Selected is not { } profile || Connected)
            return;
        if (DriveInfo.GetDrives().Any(drive => drive.Name[0] == profile.Letter))
            throw new IOException($"{profile.MountPoint} is already in use.");

        status.Text = $"Mounting {profile.Name} on {profile.MountPoint}…";
        sessions.Add(profile.Id, await DriveSession.StartAsync(profile));
        RefreshList(profile.Id);
        status.Text = $"{profile.Name} mounted on {profile.MountPoint}.";
    }

    private async Task DisconnectAsync()
    {
        if (Selected is { } profile && sessions.ContainsKey(profile.Id))
        {
            await DisconnectAsync(profile.Id);
            status.Text = $"{profile.Name} disconnected.";
        }
    }

    private async Task DisconnectAsync(Guid id)
    {
        var session = sessions[id];
        await session.DisconnectAsync();
        session.Dispose();
        sessions.Remove(id);
        RefreshList(id);
    }

    private Task OpenAsync()
    {
        if (Selected is { } profile && Connected)
            Brand.Open(profile.ExplorerPath);
        return Task.CompletedTask;
    }

    private Task RemoveAsync()
    {
        if (Selected is { } profile && !Connected && MessageBox.Show(this,
            $"Remove {profile.Name} from the list? Its local settings and cache will be kept for recovery.",
            Brand.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
        {
            profile.Archive();
            profiles.Remove(profile);
            RefreshList();
            status.Text = "Connection removed from the list.";
        }
        return Task.CompletedTask;
    }

    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (closing || (!busy && sessions.Count == 0))
            return;
        e.Cancel = true;
        await RunAsync(async () =>
        {
            foreach (Guid id in sessions.Keys.ToArray())
                await DisconnectAsync(id);
            closing = true;
            Close();
        });
    }
}
