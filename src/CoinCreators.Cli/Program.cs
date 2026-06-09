using CoinCreators.Core;
using CoinCreators.Generators.Masternode;
using CoinCreators.Generators.Pos;
using CoinCreators.Generators.Pow;
using CoinCreators.Generators.Token;

namespace CoinCreators.Cli;

/// <summary>The <c>coincreators</c> command-line entry point.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            return Usage();
        }

        try
        {
            return args[0] switch
            {
                "new" => CmdNew(args),
                "validate" => CmdValidate(args),
                "algos" => CmdAlgos(),
                "address-prefix" => CmdAddressPrefix(args),
                "-h" or "--help" or "help" => Usage(),
                _ => Fail($"unknown command '{args[0]}'"),
            };
        }
        catch (Exception ex) when (ex is IOException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return Fail(ex.Message);
        }
    }

    private static int CmdNew(string[] args)
    {
        string? recipe = GetOption(args, "--recipe");
        string? basePath = GetOption(args, "--base");
        string? outPath = GetOption(args, "--out");
        if (recipe is null || basePath is null || outPath is null)
        {
            return Fail("new requires --recipe <f> --base <dir> --out <dir>");
        }

        CoinSpec spec = RecipeLoader.Load(recipe);
        ICoinGenerator[] generators =
        [
            new BitcoinPowGenerator(),
            new NamecoinPowGenerator(),
            new GroestlcoinPowGenerator(),
            new LitecoinPowGenerator(),
            new MonacoinPowGenerator(),
            new DigiBytePowGenerator(),
            new DogecoinPowGenerator(),
            new FlorincoinPowGenerator(),
            new VertcoinPowGenerator(),
            new FeathercoinPowGenerator(),
            new PepecoinPowGenerator(),
            new VergePowGenerator(),
            new MyriadcoinPowGenerator(),
            new EcashPowGenerator(),
            new BitcoinGoldPowGenerator(),
            new KomodoPowGenerator(),
            new DashMasternodeGenerator(),
            new SyscoinMasternodeGenerator(),
            new PivxPosGenerator(),
            new ParticlPosGenerator(),
            new PeercoinPosGenerator(),
            new RavencoinTokenGenerator(),
        ];
        var pipeline = new GenerationPipeline(generators, new AlgorithmCatalogue());
        GenerationResult result = pipeline.Run(spec, basePath, outPath);

        if (!result.Success)
        {
            Console.Error.WriteLine("generation failed:");
            foreach (Diagnostic d in result.Diagnostics)
            {
                Console.Error.WriteLine("  " + d);
            }

            return 1;
        }

        Console.WriteLine($"Generated {spec.Identity.Name} ({spec.Identity.Ticker}) into {outPath}");
        if (result.Genesis.Count == 0)
        {
            // Exotic-algorithm bases (X11/Quark/X16R) mine their genesis at build time via the
            // daemon (compile-and-mine / GenesisH0); the constants aren't known here.
            Console.WriteLine("  genesis: mined by the daemon at build time (compile-and-mine).");
        }
        else
        {
            foreach (string network in CoinSpec.NetworkOrder)
            {
                if (result.Genesis.TryGetValue(network, out var g))
                {
                    Console.WriteLine($"  {network,-8} genesis {g.BlockHashHex} (nonce {g.Nonce})");
                }
            }
        }

        Console.WriteLine($"  {result.Files.Count} files written.");
        return 0;
    }

    private static int CmdValidate(string[] args)
    {
        string? recipe = GetOption(args, "--recipe");
        if (recipe is null)
        {
            return Fail("validate requires --recipe <f>");
        }

        CoinSpec spec = RecipeLoader.Load(recipe);
        IReadOnlyList<Diagnostic> issues = RecipeValidator.Validate(spec);
        if (issues.Count == 0)
        {
            Console.WriteLine($"OK: {spec.Identity.Name} recipe is valid.");
            return 0;
        }

        foreach (Diagnostic d in issues)
        {
            Console.Error.WriteLine(d.ToString());
        }

        return 1;
    }

    private static int CmdAlgos()
    {
        var catalogue = new AlgorithmCatalogue();
        Console.WriteLine("Algorithms:");
        foreach (var d in catalogue.Descriptors)
        {
            Console.WriteLine($"  {d.Id,-10} {d.Class,-13} {d.DisplayName}");
        }

        return 0;
    }

    private static int CmdAddressPrefix(string[] args)
    {
        if (args.Length < 2 || args[1].Length != 1)
        {
            return Fail("address-prefix requires a single leading character, e.g. `address-prefix M`");
        }

        char want = args[1][0];
        AddressPrefixSolver.Solution s = AddressPrefixSolver.Solve(want);
        if (!s.Found)
        {
            Console.WriteLine($"No chain-wide address can start with '{want}'.");
            Console.WriteLine("Only the FIRST character is a chain parameter (set by the base58 version byte);");
            Console.WriteLine("'0', 'O', 'I', 'l' are not in the base58 alphabet, and some characters only occur");
            Console.WriteLine("as unstable boundary cases. A multi-character prefix like \"M00n\" is a per-address");
            Console.WriteLine("wallet vanity grind, not a chain setting.");
            return 1;
        }

        string sample = Base58Check.Encode(s.VersionByte, new byte[20]);
        Console.WriteLine($"Leading '{want}'  ->  base58 version byte {s.VersionByte} (0x{s.VersionByte:x2})");
        Console.WriteLine($"  set as pubkeyAddressPrefix / scriptAddressPrefix in the recipe network(s).");
        Console.WriteLine($"  example address (zero hash): {sample}");
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.Ordinal))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("error: " + message);
        return 2;
    }

    private static int Usage()
    {
        Console.WriteLine("""
            coincreators — a from-scratch coin foundry

            Usage:
              coincreators new --recipe <recipe.json> --base <bitcoin-source-tree> --out <dir>
              coincreators validate --recipe <recipe.json>
              coincreators algos
              coincreators address-prefix <char>   (e.g. M — solves the base58 version byte)
            """);
        return 0;
    }
}
