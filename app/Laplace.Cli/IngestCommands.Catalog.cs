using System.Text.Json;

namespace Laplace.Cli;

internal static class IngestCatalogCommands
{
    internal static int Run(string[] args)
    {
        if (args.Length == 0 || args.Length > 2 || (args.Length == 2 && args[1] is not ("--json" or "--categories")))
        {
            Console.Error.WriteLine("usage: laplace ingest catalog [--json | --categories]");
            return 2;
        }
        var catalog = NativeRecipeCatalog.Catalog;
        if (args[0] == "--list-sources")
        {
            foreach (var source in catalog.Sources) Console.WriteLine(source.Name);
            return 0;
        }
        if (args[0] == "--list-categories" || args.Contains("--categories", StringComparer.Ordinal))
        {
            foreach (var cat in catalog.Sources.Select(static s => s.Category).Where(static c => c.Length > 0).Distinct(StringComparer.Ordinal))
                Console.WriteLine(cat);
            return 0;
        }
        if (args.Contains("--json", StringComparer.Ordinal) || args[0] == "--catalog")
        {
            Console.WriteLine(JsonSerializer.Serialize(catalog, new JsonSerializerOptions
            { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
            return 0;
        }
        foreach (var source in catalog.Sources)
        {
            string command = source.Aliases.FirstOrDefault() ?? source.Name;
            string flags = (source.Category.Length > 0 ? $" [{source.Category}]" : "")
                + (source.Foundation ? " (foundation)" : "")
                + (source.OptIn ? " (opt-in)" : "");
            Console.WriteLine($"{command}: {source.Name}{flags}" + (source.Aliases.Count > 0 ? $" (aliases: {string.Join(", ", source.Aliases)})" : ""));
            Console.WriteLine($"  witness: {source.Witness}" + (source.Lineage.Length > 0 ? $"; lineage: {source.Lineage}" : ""));
            Console.WriteLine($"  content: {string.Join("; ", source.Files.Count > 0 ? source.Files : source.Roots)}");
            foreach (var recipe in source.Recipes)
                Console.WriteLine($"  {recipe.Name} [{recipe.Grammar}]: {string.Join(" ", recipe.Match)}");
            if (source.Reads.Count > 0) Console.WriteLine($"  formats: {string.Join(", ", source.Reads)}");
            if (source.After.Count > 0) Console.WriteLine($"  after: {string.Join(", ", source.After)}");
            if (source.Held.Length > 0) Console.WriteLine($"  held: {source.Held}");
        }
        Console.WriteLine("File decomposers:");
        foreach (var format in catalog.Formats)
            Console.WriteLine($"  {format.Name} [{format.Grammar}]: {string.Join(" ", format.Match)}");
        Console.WriteLine("Operator commands:");
        foreach (string command in IngestDispatchTable.RegisteredKeys.Except(catalog.Sources.Select(s => s.Name), StringComparer.OrdinalIgnoreCase)
            .Where(command => command is not ("model" or "safetensor")).Order(StringComparer.Ordinal))
            Console.WriteLine("  " + command + (command == "safetensors" ? " (aliases: model, safetensor)" : ""));
        return 0;
    }
}
