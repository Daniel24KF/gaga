using Mono.Cecil;

// AsmFix <pluginsDirectory>
//
// The game's Assembly-CSharp was obfuscated with names that contain characters no
// compiler accepts ("#ua-mV(7b?P78!5?'l3,a:18"), and some of those names appear as
// *type references* whose resolution scope is the core library. Mono binds lazily, so
// the shipped Windows build never notices; UnityLinker (which runs before IL2CPP for
// Android) resolves everything and aborts the build:
//
//   System.ArgumentException: Unresolved type reference :
//   BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18
//   in module `Assembly_CSharp.dll` with scope `mscorlib, Version=2.0.0.0, ...`
//
// This tool redirects only those references - illegal identifier characters and a core
// library (or nested-junk) scope - to System.Object, which every assembly can resolve.
// Nothing else in the metadata is touched: legal names, definitions, IL and signatures
// of the game's real code stay exactly as they are.

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: AsmFix <pluginsDirectory>");
    return 2;
}

string directory = args[0];
if (!Directory.Exists(directory))
{
    Console.WriteLine($"AsmFix: no directory at {directory}");
    return 0;
}

const int logLimit = 25;
int totalFixed = 0;
int filesChanged = 0;
int memberRefsLeft = 0;
int nestedFixed = 0;

string[] searchDirectories = args.Skip(1).Where(Directory.Exists).ToArray();
Console.WriteLine($"AsmFix: plugins={directory} extraSearchDirs={string.Join(", ", searchDirectories)}");

foreach (string dll in Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
{
    string fileName = Path.GetFileName(dll);
    AssemblyDefinition? assembly = null;

    try
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(directory);
        foreach (string searchDirectory in searchDirectories)
        {
            resolver.AddSearchDirectory(searchDirectory);
        }

        assembly = AssemblyDefinition.ReadAssembly(dll, new ReaderParameters
        {
            ReadingMode = ReadingMode.Immediate,
            InMemory = true,
            ReadSymbols = false,
            AssemblyResolver = resolver,
        });

        var junk = new List<TypeReference>();
        foreach (TypeReference reference in assembly.MainModule.GetTypeReferences())
        {
            if (!HasIllegalCharacters(reference.Name))
            {
                continue;
            }

            // Only touch references that genuinely cannot be resolved: a real type that
            // happens to live in this module or in a resolvable assembly must not change.
            bool resolvable;
            try
            {
                resolvable = reference.Resolve() is not null;
            }
            catch (Exception)
            {
                resolvable = false;
            }

            if (resolvable)
            {
                continue;
            }

            string scope = reference.Scope?.Name ?? string.Empty;
            junk.Add(reference);
            if (junk.Count <= logLimit)
            {
                Console.WriteLine($"  {fileName}: junk name='{reference.Name}' ns='{reference.Namespace}' scope='{scope}' nested={reference.DeclaringType?.FullName ?? "-"}");
            }
        }

        if (junk.Count == 0)
        {
            continue;
        }

        foreach (TypeReference reference in junk)
        {
            if (reference.DeclaringType is not null)
            {
                reference.DeclaringType = null;
                nestedFixed++;
            }

            reference.Namespace = "System";
            reference.Name = "Object";
            totalFixed++;
        }

        // Members hanging off those references cannot be repaired by renaming alone;
        // report them so the next iteration knows what IL2CPP would hit next.
        foreach (MemberReference member in assembly.MainModule.GetMemberReferences())
        {
            if (member.DeclaringType is not null && HasIllegalCharacters(member.Name))
            {
                memberRefsLeft++;
            }
        }

        string temporary = dll + ".fixed";
        assembly.Write(temporary);
        assembly.Dispose();
        assembly = null;

        File.Delete(dll);
        File.Move(temporary, dll);
        filesChanged++;
        Console.WriteLine($"  {fileName}: rewritten ({junk.Count} reference(s))");
    }
    catch (Exception exception)
    {
        assembly?.Dispose();
        Console.WriteLine($"  {fileName}: skipped ({exception.GetType().Name}: {exception.Message})");
    }
}

Console.WriteLine($"AsmFix: redirected {totalFixed} illegal type reference(s) ({nestedFixed} were nested) in {filesChanged} file(s); {memberRefsLeft} illegal member reference(s) left untouched");
return 0;

static bool HasIllegalCharacters(string? name)
{
    if (string.IsNullOrEmpty(name))
    {
        return false;
    }

    foreach (char character in name)
    {
        if (char.IsLetterOrDigit(character))
        {
            continue;
        }

        switch (character)
        {
            case '_':
            case '.':
            case '`':
            case '<':
            case '>':
            case '$':
            case '@':
                continue;
            default:
                return true;
        }
    }

    return false;
}
