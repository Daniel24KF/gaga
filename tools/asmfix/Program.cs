using Mono.Cecil;

// AsmFix <pluginsDirectory> [extraAssemblySearchDir ...]
//
// The game's Assembly-CSharp was protected with metadata UnityLinker refuses to load:
//
//   System.ArgumentException: Unresolved type reference :
//   BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18
//   in module `Assembly_CSharp.dll` with scope `mscorlib, Version=2.0.0.0, ...`
//
// Mono binds references lazily, which is why the shipped Windows build runs, but the
// Android pipeline runs UnityLinker over everything first and it aborts.
//
// Two independent corruptions are repaired here, both by re-pointing metadata only:
//
//   1. SELF-SCOPED REFERENCES. A TypeReference to a type that is defined in this very
//      module but whose resolution scope says `mscorlib`. UnityLinker tries to find it in
//      mscorlib and fails. Fix: point the reference at the local TypeDefinition (and, for
//      nested types, chain DeclaringType to the real definitions).
//
//   2. DANGLING OBFUSCATED REFERENCES. A TypeReference whose name contains characters no
//      compiler accepts and which matches nothing anywhere. Fix: redirect it to
//      System.Object, which every assembly can resolve.
//
// Everything else - real names, real definitions, IL - is left byte-for-byte alone.
// The tool always prints a report, so a run tells us exactly what the metadata contains
// even when nothing needs fixing.

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: AsmFix <pluginsDirectory> [searchDir ...]");
    return 2;
}

string directory = args[0];
if (!Directory.Exists(directory))
{
    Console.WriteLine($"AsmFix: no directory at {directory}");
    return 0;
}

string[] searchDirectories = args.Skip(1).Where(Directory.Exists).ToArray();
Console.WriteLine($"AsmFix: plugins={directory}");
Console.WriteLine($"AsmFix: extraSearchDirs=[{string.Join("; ", searchDirectories)}]");

int filesScanned = 0;
int filesChanged = 0;
int selfScopedFixed = 0;
int redirected = 0;
int nestedRedirected = 0;
int illegalTypeDefs = 0;
int corlibTypeRefs = 0;
int logLimit = 40;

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

        ModuleDefinition module = assembly.MainModule;
        filesScanned++;

        // Every type this module defines, by full name, plus the definition itself and
        // the chain of declaring types needed to rebuild a nested reference correctly.
        var definitions = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        var pending = new Stack<TypeDefinition>(module.Types);
        while (pending.Count > 0)
        {
            TypeDefinition type = pending.Pop();
            if (!definitions.ContainsKey(type.FullName))
            {
                definitions.Add(type.FullName, type);
            }

            if (HasIllegalCharacters(type.Name))
            {
                illegalTypeDefs++;
                if (illegalTypeDefs <= logLimit)
                {
                    Console.WriteLine($"  {fileName}: ILLEGAL TypeDef '{type.FullName}' base='{type.BaseType?.FullName ?? "-"}' methods={type.Methods.Count}");
                }
            }

            foreach (TypeDefinition nested in type.NestedTypes)
            {
                pending.Push(nested);
            }
        }

        List<TypeReference> typeReferences = module.GetTypeReferences().ToList();
        var toRescope = new List<TypeReference>();
        var toRedirect = new List<TypeReference>();

        foreach (TypeReference reference in typeReferences)
        {
            string scope = reference.Scope?.Name ?? string.Empty;
            bool corlibScoped =
                scope == "mscorlib" ||
                scope == "System.Private.CoreLib" ||
                scope == "netstandard" ||
                scope == "System.Runtime";

            if (corlibScoped)
            {
                corlibTypeRefs++;
            }

            // 1. Does this module define the very type the reference names?
            if (definitions.ContainsKey(reference.FullName))
            {
                if (corlibScoped || reference.DeclaringType is not null || reference.Scope is ModuleDefinition)
                {
                    toRescope.Add(reference);
                }

                continue;
            }

            // 2. Anything else with an impossible name is dangling - send it to Object.
            if (HasIllegalCharacters(reference.Name) || (reference.DeclaringType is not null && HasIllegalCharacters(reference.DeclaringType.Name)))
            {
                bool resolvable;
                try
                {
                    resolvable = reference.Resolve() is not null;
                }
                catch (Exception)
                {
                    resolvable = false;
                }

                if (!resolvable)
                {
                    toRedirect.Add(reference);
                    if (redirected + toRedirect.Count <= logLimit)
                    {
                        Console.WriteLine($"  {fileName}: DANGLING name='{reference.Name}' ns='{reference.Namespace}' scope='{scope}' declaring={reference.DeclaringType?.FullName ?? "-"}");
                    }
                }
            }
            else if (corlibScoped && IsGameLookingName(reference))
            {
                // A legal-looking name scoped to mscorlib that this module also cannot
                // define: worth seeing, but do not touch it blindly.
                if (corlibTypeRefs <= logLimit)
                {
                    Console.WriteLine($"  {fileName}: odd corlib ref '{reference.FullName}'");
                }
            }
        }

        if (toRescope.Count == 0 && toRedirect.Count == 0)
        {
            continue;
        }

        foreach (TypeReference reference in toRescope)
        {
            TypeDefinition definition = definitions[reference.FullName];
            if (definition.DeclaringType is not null)
            {
                reference.DeclaringType = definition.DeclaringType;
                reference.Namespace = definition.Namespace;
                reference.Name = definition.Name;
            }
            else
            {
                reference.DeclaringType = null;
                reference.Namespace = definition.Namespace;
                reference.Name = definition.Name;
                reference.Scope = module;
            }

            selfScopedFixed++;
            if (selfScopedFixed <= logLimit)
            {
                Console.WriteLine($"  {fileName}: RESCOPE '{reference.FullName}' -> local definition");
            }
        }

        foreach (TypeReference reference in toRedirect)
        {
            if (reference.DeclaringType is not null)
            {
                reference.DeclaringType = null;
                nestedRedirected++;
            }

            reference.Namespace = "System";
            reference.Name = "Object";
            redirected++;
        }

        string temporary = dll + ".fixed";
        assembly.Write(temporary);
        assembly.Dispose();
        assembly = null;

        File.Delete(dll);
        File.Move(temporary, dll);
        filesChanged++;
        Console.WriteLine($"  {fileName}: rewritten ({toRescope.Count} rescoped, {toRedirect.Count} redirected)");
    }
    catch (Exception exception)
    {
        assembly?.Dispose();
        Console.WriteLine($"  {fileName}: skipped ({exception.GetType().Name}: {exception.Message})");
    }
}

Console.WriteLine($"AsmFix: scanned {filesScanned} file(s); typeRefs scoped to a core library: {corlibTypeRefs}; illegal TypeDefs: {illegalTypeDefs}");
Console.WriteLine($"AsmFix: rescoped {selfScopedFixed} self reference(s), redirected {redirected} dangling reference(s) ({nestedRedirected} nested) in {filesChanged} rewritten file(s)");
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

// Names that look like they belong to the game rather than the BCL: no dots, not a
// known System type. Used only for reporting.
static bool IsGameLookingName(TypeReference reference)
{
    string ns = reference.Namespace ?? string.Empty;
    return ns.Length > 0 && !ns.StartsWith("System", StringComparison.Ordinal);
}
