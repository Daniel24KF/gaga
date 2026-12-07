using Mono.Cecil;

// AsmFix <pluginsDirectory> [extraAssemblySearchDir ...]
//
// WHY THIS EXISTS
// ---------------
// CHICKENWAR's Assembly-CSharp was protected with metadata names that no compiler would
// ever emit ("#ua-mV(7b?P78!5?'l3,a:18", plus thousands of names built out of random ASCII
// punctuation and Unicode format characters). Mono binds references lazily, so the shipped
// Windows build runs, but the Android pipeline runs UnityLinker over everything first and
// it aborts with:
//
//   System.ArgumentException: Unresolved type reference :
//   BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18
//   in module `Assembly_CSharp.dll` with scope `mscorlib, Version=2.0.0.0, ...`
//
// WHAT IT DOES
// ------------
// 1. SANITIZE. Every metadata name (types, methods, fields, parameters, generic parameters,
//    member references, the assembly identity) is rewritten so it only contains characters
//    that are legal and boring. Anything else becomes '_', and the name gains a stable
//    fingerprint of the original ("_ua_mV_7b_P78_5__l3_a_18_3f2a1b9c") because the
//    obfuscator emits hundreds of names built only from Unicode format characters: cleaning
//    those to plain '_' would map many *distinct* types onto the *same* name, and IL2CPP
//    then dies with "Unhandled compare for <Module>/_______ ... and <Module>/_______ ..."
//    while collecting generics. The fingerprint is derived from the original string, so a
//    definition and the references to it always agree (in every assembly) while every name
//    stays unique.
// 2. RESCOPE. A reference to a type that this very module defines, but whose resolution
//    scope says `mscorlib`, is re-pointed at the local TypeDefinition.
// 3. REDIRECT. A reference that still cannot be resolved anywhere is pointed at
//    System.Object so the linker has something valid to bind.
//
// It always prints a per-assembly report - type refs, names sanitised, refs rescoped,
// refs redirected, and how often the obfuscated probe string still occurs in the raw bytes -
// so even a run that fixes nothing tells us exactly what the metadata contains.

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

const string probe = "#ua-mV";

int totalSanitized = 0;
int totalRescoped = 0;
int totalRedirected = 0;
int totalFailures = 0;

foreach (string dll in Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
{
    string fileName = Path.GetFileName(dll);
    AssemblyDefinition? assembly = null;

    try
    {
        int probeHits = MetadataNames.CountOccurrences(File.ReadAllBytes(dll), probe);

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
        int sanitized = MetadataNames.Sanitize(assembly.Name);

        foreach (TypeDefinition type in MetadataNames.AllTypes(module))
        {
            sanitized += MetadataNames.Sanitize(type);

            foreach (MethodDefinition method in type.Methods)
            {
                sanitized += MetadataNames.Sanitize(method);
                foreach (ParameterDefinition parameter in method.Parameters)
                {
                    sanitized += MetadataNames.Sanitize(parameter);
                }

                if (method.HasGenericParameters)
                {
                    foreach (GenericParameter genericParameter in method.GenericParameters)
                    {
                        sanitized += MetadataNames.Sanitize(genericParameter);
                    }
                }
            }

            foreach (FieldDefinition field in type.Fields)
            {
                sanitized += MetadataNames.Sanitize(field);
            }

            if (type.HasGenericParameters)
            {
                foreach (GenericParameter genericParameter in type.GenericParameters)
                {
                    sanitized += MetadataNames.Sanitize(genericParameter);
                }
            }
        }

        // References whose *original* name was obfuscated. Only these may ever be
        // redirected: an ordinary engine reference that our resolver merely cannot see
        // (UnityEngine.CoreModule is not always where Cecil looks) must be left untouched,
        // otherwise a valid signature such as Scene::get_handle() gets wrecked.
        var obfuscated = new HashSet<TypeReference>();
        int typeRefCount = 0;
        foreach (TypeReference reference in module.GetTypeReferences())
        {
            typeRefCount++;
            if (!string.Equals(MetadataNames.Clean(reference.Name), reference.Name, StringComparison.Ordinal))
            {
                obfuscated.Add(reference);
            }

            sanitized += MetadataNames.Sanitize(reference);
        }

        foreach (MemberReference reference in module.GetMemberReferences())
        {
            sanitized += reference switch
            {
                MethodReference method => MetadataNames.Sanitize(method),
                FieldReference field => MetadataNames.Sanitize(field),
                _ => 0,
            };
        }

        var definitions = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (TypeDefinition type in MetadataNames.AllTypes(module))
        {
            if (!definitions.ContainsKey(type.FullName))
            {
                definitions.Add(type.FullName, type);
            }
        }

        int rescoped = 0;
        int redirected = 0;

        foreach (TypeReference reference in module.GetTypeReferences())
        {
            if (definitions.TryGetValue(reference.FullName, out TypeDefinition? definition))
            {
                bool pointsAtThisModule = reference.Scope is ModuleDefinition;
                if (!pointsAtThisModule || reference.DeclaringType is not null)
                {
                    reference.DeclaringType = definition.DeclaringType;
                    if (definition.DeclaringType is null)
                    {
                        reference.Scope = module;
                    }

                    reference.Namespace = definition.Namespace;
                    reference.Name = definition.Name;
                    rescoped++;
                }

                continue;
            }

            if (!obfuscated.Contains(reference))
            {
                continue;
            }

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

            if (redirected < 15)
            {
                Console.WriteLine($"  {fileName}: UNRESOLVED '{reference.FullName}' scope='{reference.Scope?.Name ?? "?"}' outer='{reference.DeclaringType?.FullName ?? "-"}'");
            }

            reference.DeclaringType = null;
            reference.Namespace = "System";
            reference.Name = "Object";
            redirected++;
        }

        totalSanitized += sanitized;
        totalRescoped += rescoped;
        totalRedirected += redirected;

        Console.WriteLine($"  {fileName}: assembly='{assembly.Name.Name}' typeRefs={typeRefCount} namesSanitized={sanitized} rescoped={rescoped} redirected={redirected} probeHits={probeHits}");

        bool changed = sanitized > 0 || rescoped > 0 || redirected > 0;
        if (changed)
        {
            string temporary = dll + ".fixed";
            assembly.Write(temporary);
            assembly.Dispose();
            assembly = null;
            File.Delete(dll);
            File.Move(temporary, dll);
            Console.WriteLine($"  {fileName}: rewritten; probeHits after rewrite={MetadataNames.CountOccurrences(File.ReadAllBytes(dll), probe)}");
        }
        else
        {
            assembly.Dispose();
            assembly = null;
        }
    }
    catch (Exception exception)
    {
        assembly?.Dispose();
        totalFailures++;
        Console.WriteLine($"  {fileName}: FAILED ({exception.GetType().Name}: {exception.Message})");
    }
}

Console.WriteLine($"AsmFix: sanitized {totalSanitized} name(s), rescoped {totalRescoped} self reference(s), redirected {totalRedirected} unresolved reference(s); {totalFailures} file failure(s)");
return 0;

internal static class MetadataNames
{
    public static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
    {
        var pending = new Stack<TypeDefinition>(module.Types);
        while (pending.Count > 0)
        {
            TypeDefinition type = pending.Pop();
            yield return type;
            foreach (TypeDefinition nested in type.NestedTypes)
            {
                pending.Push(nested);
            }
        }
    }

    public static int Sanitize(TypeReference type) => Rewrite(type.Name, value => type.Name = value);

    public static int Sanitize(MethodReference method) => Rewrite(method.Name, value => method.Name = value);

    public static int Sanitize(FieldReference field) => Rewrite(field.Name, value => field.Name = value);

    public static int Sanitize(ParameterDefinition parameter) =>
        string.IsNullOrEmpty(parameter.Name) ? 0 : Rewrite(parameter.Name, value => parameter.Name = value);

    public static int Sanitize(GenericParameter parameter) => Rewrite(parameter.Name, value => parameter.Name = value);

    public static int Sanitize(AssemblyNameDefinition name) => Rewrite(name.Name, value => name.Name = value);

    private static int Rewrite(string current, Action<string> assign)
    {
        string cleaned = Clean(current);
        if (string.Equals(cleaned, current, StringComparison.Ordinal))
        {
            return 0;
        }

        // Collisions are fatal, not cosmetic. The obfuscator emitted hundreds of names made
        // only of Unicode format characters, so cleaning them to '_' maps many *distinct*
        // types onto the *same* name. IL2CPP then cannot order two different types and dies
        // with "Unhandled compare for <Module>/_______ ... and <Module>/_______ ..." while
        // collecting generics. A stable hash of the original name keeps every name unique
        // and still matches definitions with the references to them (both see the same
        // original string, in every assembly).
        assign(cleaned + "_" + Fingerprint(current));
        return 1;
    }

    private static string Fingerprint(string value)
    {
        uint hash = 2166136261;
        foreach (char character in value)
        {
            hash ^= (byte)(character & 0xFF);
            hash *= 16777619;
            hash ^= (byte)(character >> 8);
            hash *= 16777619;
        }

        return hash.ToString("x8");
    }

    public static string Clean(string name)
    {
        char[] characters = name.ToCharArray();
        bool changed = false;
        for (int index = 0; index < characters.Length; index++)
        {
            if (!IsLegal(characters[index]))
            {
                characters[index] = '_';
                changed = true;
            }
        }

        return changed ? new string(characters) : name;
    }

    private static bool IsLegal(char character)
    {
        // Keep everything Roslyn, Unity and IL2CPP emit themselves; replace the rest.
        // '=' is needed by __StaticArrayInitTypeSize=N, '|' by Roslyn local functions,
        // '-' and '.' by assembly and namespace identities.
        if (character == '_' || character == '.' || character == '`' || character == '<' ||
            character == '>' || character == '$' || character == '@' || character == '=' ||
            character == '|' || character == '-')
        {
            return true;
        }

        return character < 0x7F && char.IsLetterOrDigit(character);
    }

    public static int CountOccurrences(byte[] haystack, string needle)
    {
        byte[] pattern = System.Text.Encoding.ASCII.GetBytes(needle);
        int hits = 0;
        for (int index = 0; index <= haystack.Length - pattern.Length; index++)
        {
            bool match = true;
            for (int offset = 0; offset < pattern.Length; offset++)
            {
                if (haystack[index + offset] != pattern[offset])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                hits++;
                index += pattern.Length - 1;
            }
        }

        return hits;
    }
}
