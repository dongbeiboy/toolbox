using System.Text;
using TOfont.Cli;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
try
{
    Console.InputEncoding = new UTF8Encoding(false);
    Console.OutputEncoding = new UTF8Encoding(false);
}
catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
{
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

return await CliApp.ExecuteAsync(args, Console.Out, Console.Error, Console.In, cts.Token);
