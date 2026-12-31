using System.IO.Pipes;

namespace SDPhotoImport;

static class Program
{
    const string InstanceName = "SDPhotoImport-single-instance";

    [STAThread]
    static void Main(string[] args)
    {
        var card = args.Length > 0 ? NormalizeCard(args[0]) : null;

        // If the app is already open, hand it the card instead of opening a second window.
        using var mutex = new Mutex(true, InstanceName, out bool first);
        if (!first)
        {
            SendToRunningApp(card);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetDefaultFont(new Font("Segoe UI", 10F));
        using var form = new MainForm(card, Settings.DataFolder);
        _ = ListenAsync(form);
        Application.Run(form);
    }

    /// <summary>AutoPlay passes "E:\", which Windows' quoting rules turn into E:" with a stray quote.</summary>
    internal static string NormalizeCard(string argument)
    {
        var path = argument.Trim().Trim('"');
        return path.EndsWith(':') ? path + "\\" : path;
    }

    static void SendToRunningApp(string? card)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", InstanceName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            using var writer = new StreamWriter(pipe);
            writer.Write(card ?? "");
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { }
    }

    static async Task ListenAsync(MainForm form)
    {
        while (!form.IsDisposed)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(InstanceName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe);
                var card = await reader.ReadToEndAsync();
                form.OpenCard(card.Length > 0 ? card : null);
            }
            catch (IOException) { await Task.Delay(500); }
        }
    }
}
