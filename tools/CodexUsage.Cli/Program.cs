using System.Globalization;
using System.Text;
using CodexUsage;
using CodexUsage.Report;

internal static class Program
{
    private const string UsageText =
        "usage: codexusage <daily|monthly|today> --json [--offline|-O] [--timezone|-z <tz>] " +
        "[--since|-s <date>] [--until|-u <date>] [--speed <auto|standard|flex|fast>]";

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyyMMdd"];

    private static int Main(string[] args)
    {
        ReportKind? kind = null;
        bool json = false;
        PricingMode pricing = PricingMode.Online;
        string? timeZone = null;
        DateOnly? since = null;
        DateOnly? until = null;
        SpeedOption speed = SpeedOption.Auto;

        int i = 0;
        while (i < args.Length)
        {
            string arg = args[i++];
            string? inline = null;
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = arg.IndexOf('=');
                if (eq > 0)
                {
                    inline = arg[(eq + 1)..];
                    arg = arg[..eq];
                }
            }

            switch (arg)
            {
                case "daily" when inline is null:
                    kind = ReportKind.Daily;
                    break;
                case "monthly" when inline is null:
                    kind = ReportKind.Monthly;
                    break;
                case "today" when inline is null:
                    kind = ReportKind.Today;
                    break;
                case "--json" or "-j" when inline is null:
                    json = true;
                    break;
                case "--offline" or "-O" when inline is null:
                    pricing = PricingMode.Offline;
                    break;
                case "--timezone" or "-z":
                    if (!TryTakeValue(args, ref i, inline, out timeZone))
                        return UsageError();
                    break;
                case "--since" or "-s":
                {
                    if (!TryTakeValue(args, ref i, inline, out string value))
                        return UsageError();
                    if (!DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
                    {
                        Console.Error.WriteLine($"error: invalid --since date: {value}");
                        return 2;
                    }
                    since = date;
                    break;
                }
                case "--until" or "-u":
                {
                    if (!TryTakeValue(args, ref i, inline, out string value))
                        return UsageError();
                    if (!DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
                    {
                        Console.Error.WriteLine($"error: invalid --until date: {value}");
                        return 2;
                    }
                    until = date;
                    break;
                }
                case "--speed":
                {
                    if (!TryTakeValue(args, ref i, inline, out string value))
                        return UsageError();
                    switch (value)
                    {
                        case "auto": speed = SpeedOption.Auto; break;
                        case "standard": speed = SpeedOption.Standard; break;
                        case "flex": speed = SpeedOption.Flex; break;
                        case "fast": speed = SpeedOption.Fast; break;
                        default: return UsageError();
                    }
                    break;
                }
                default:
                    return UsageError();
            }
        }

        if (kind is null)
            return UsageError();

        if (!json)
        {
            Console.Error.WriteLine("error: only --json output is supported");
            return 2;
        }

        DateTimeOffset now;
        string? testNow = Environment.GetEnvironmentVariable("CCUSAGE_TEST_NOW");
        if (testNow is not null)
        {
            if (!DateTimeOffset.TryParse(testNow, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out now))
            {
                Console.Error.WriteLine($"CCUSAGE_TEST_NOW={testNow} is not an RFC 3339 instant");
                return 2;
            }
        }
        else
        {
            now = DateTimeOffset.UtcNow;
        }

        var request = new ReportRequest(kind.Value, null, now, timeZone, pricing, speed, since, until);

        string output;
        try
        {
            output = CodexReport.RenderJson(request);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        WriteStdout(output);
        return 0;
    }

    /// <summary>Takes the option value from <c>--opt=value</c> or the next argument.</summary>
    private static bool TryTakeValue(string[] args, ref int i, string? inline, out string value)
    {
        if (inline is not null)
        {
            value = inline;
            return true;
        }

        if (i < args.Length)
        {
            value = args[i++];
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static int UsageError()
    {
        Console.Error.WriteLine(UsageText);
        return 2;
    }

    /// <summary>Writes UTF-8 without BOM, byte-exact, with no newline translation.</summary>
    private static void WriteStdout(string text)
    {
        using var stdout = Console.OpenStandardOutput();
        byte[] bytes = new UTF8Encoding(false).GetBytes(text);
        stdout.Write(bytes, 0, bytes.Length);
        stdout.Flush();
    }
}
