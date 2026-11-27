using System;
using System.IO;
using System.Threading;
using SmartCad.Coverage;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
            return CoverageChecks.Run();
        if (args.Length < 1 || args.Length > 2)
        {
            Console.Error.WriteLine("Usage: CoverageReplay <snapshot.json> [result.json]");
            return 2;
        }

        try
        {
            CoverageSnapshot snapshot;
            using (Stream source = File.OpenRead(args[0]))
                snapshot = CoverageSnapshot.Read(source);
            if (args.Length == 2 &&
                string.Equals(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Output must differ from the input snapshot.");
            CoverageResult result = DrawingCoverage.Compare(snapshot, CancellationToken.None);
            using Stream output = args.Length == 2 ? File.Create(args[1]) : Console.OpenStandardOutput();
            CoverageSnapshot.Write(output, result);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
