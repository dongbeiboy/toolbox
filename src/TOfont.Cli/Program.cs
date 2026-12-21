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

return CliApp.Execute(args, Console.Out, Console.Error, Console.In);
