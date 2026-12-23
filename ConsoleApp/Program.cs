using ConsoleApp;

// AllowAutoRedirect = false: a redirect must not be able to bypass the private-range target check.
using var httpClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
httpClient.Timeout = TimeSpan.FromSeconds(10);

return await Cli.Build(httpClient, Console.Out, Console.Error)
    .Parse(args)
    .InvokeAsync();