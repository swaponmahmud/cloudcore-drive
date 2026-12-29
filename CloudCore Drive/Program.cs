using System.Reflection;
using System.Diagnostics;

namespace CloudCoreDrive;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--about"])
        {
            Application.Run(new AboutForm());
            return;
        }

        using var mutex = new Mutex(true, @"Local\CloudCoreSoft.CloudCoreDrive", out bool first);
        if (!first)
        {
            MessageBox.Show("CloudCore Drive is already open in this Windows session.", Brand.Name);
            return;
        }

        Application.Run(new DriveForm());
    }
}

internal static class Brand
{
    private static readonly Assembly Assembly = typeof(Brand).Assembly;
    internal static string Name => Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    internal static string Publisher => Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    internal static string Version => Assembly.GetName().Version!.ToString(3);
    internal static string Website => Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "PublisherUrl").Value!;

    internal static void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}

internal sealed class AboutForm : Form
{
    internal AboutForm()
    {
        Text = $"About {Brand.Name}";
        ClientSize = new Size(410, 204);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        var website = new LinkLabel { Text = Brand.Website, AutoSize = true, Location = new Point(26, 112) };
        website.LinkClicked += (_, _) => Brand.Open(Brand.Website);

        var close = new Button { Text = "Close", Location = new Point(305, 150), Size = new Size(80, 32),
            DialogResult = DialogResult.OK };
        Controls.AddRange([
            new Label { Text = Brand.Name, AutoSize = true, Font = new Font("Segoe UI", 20, FontStyle.Bold),
                Location = new Point(22, 17) },
            new Label { Text = $"Version {Brand.Version}", AutoSize = true, Location = new Point(26, 58) },
            new Label { Text = $"Publisher: {Brand.Publisher}", AutoSize = true, Location = new Point(26, 85),
                AccessibleName = $"Publisher: {Brand.Publisher}" },
            website, close
        ]);
        AcceptButton = CancelButton = close;
    }
}
