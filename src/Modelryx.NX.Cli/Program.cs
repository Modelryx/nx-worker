using Modelryx.NX.Core;

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("Usage: Modelryx.NX.Cli <nx.snapshot.json> <output-directory> [derived-artifact]");
    return 2;
}

try
{
    var outputs = await new WorkerPipeline().RunOfflineAsync(args[0], args.Length == 3 ? args[2] : null, args[1]);
    Console.WriteLine(outputs.PartMetadataPath);
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

