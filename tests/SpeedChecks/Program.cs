using Lumen.Services;
if (!SpeedProbe.Summary([new(100,""), new(5,""), new(25,"")]).EndsWith($"{25:F1}"))
    throw new Exception("median");
if (!SpeedProbe.Summary([new(100,""), new(null,"timeout"), new(25,"")]).EndsWith("недостаточно данных"))
    throw new Exception("incomplete sample");
try
{
    await SpeedProbe.Download(SpeedProbe.Targets[0], new CancellationToken(true));
    throw new Exception("cancel");
}
catch (OperationCanceledException) { }
Console.WriteLine("Median, missing data and cancellation passed.");
if (args.Contains("--online"))
    foreach (var url in SpeedProbe.Targets)
    {
        var result = await SpeedProbe.Download(url, CancellationToken.None);
        Console.WriteLine($"{new Uri(url).Host} {result.Details}");
        if (!(result.Rate > 0)) Environment.ExitCode = 1;
    }
