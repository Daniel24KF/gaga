using Mono.Cecil;

// AsmFix <pluginsDirectory> [extraAssemblySearchDir ...]
//
// WHY THIS EXISTS
// ---------------
// CHICKENWAR's Assembly-CSharp was protected with metadata names that no compiler would
// ever emit ("#ua-mV(7b?P78!5?'l3,a:18", plus names built out of Unicode format
// characters). Mono binds references lazily, so the shipped Windows build runs, but the
// Android pipeline runs UnityLinker over everything first and it aborts with:
//
//   System.ArgumentException: Unresolved type reference :
//   BodycamPrototype.BCAirportInsertion/#ua-mV(7b?P78!5?'l3,a:18
//   in module `Assembly_CSharp.dll` with scope `mscorlib, Version=2.0.0.0, ...`
//
// WHAT IT DOES
// ------------
// 1. SANITIZE. Every metadata name (types, methods, fields, properties, events,
//    parameters, member references) is rewritten so it only contains characters that are
//    legal and boring: letters, digits, '_', '.', '`', '<', '>', '$', '@', '='.
//    Anything else becomes '_'. The rule is applied identically to definitions and to
//    references, in every assembly, so a definition and the reference to it always end up
//    with the same name and simply start resolving. This is the fix for the mangled names.
// 2. RESCOPE. A reference to a type that this very module defines, but whose resolution
//    scope says `mscorlib`, is re-pointed at the local TypeDefinition.
// 3. REDIRECT. A reference that still cannot be resolved anywhere is pointed at
//    System.Object so the linker has something valid to bind.
//
// It always prints a per-assembly report, so even a run that fixes nothing tells us exactly
// what the metadata contains.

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
        int rawHits = CountOccurrences(File.ReadAllBytes(dll), probe);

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
        int sanitized = 0;

        {
            string assemblyName = Sanitize(assembly.Name.Name);
            if (assemblyName != assembly.Name.Name)
            {
                assembly.Name.Name = assemblyName;
                sanitized++;
            }
        }

        // ---- 1. sanitize every name, definitions and references alike ----------------
        foreach (TypeDefinition type in AllTypes(module))
        {
            sanitized += SanitizeName(type);
            foreach (MethodDefinition method in type.Methods)
            {
                sanitized += SanitizeName(method);
                foreach (ParameterDefinition parameter in method.Parameters)
                {
                    sanitized += SanitizeName(parameter);
                }
            }

            foreach (FieldDefinition field in type.Fields)
            {
                sanitized += SanitizeName(field);
            }

            foreach (MethodDefinition method in type.Methods)
            {
                if (method.HasGenericParameters)
                {
                    foreach (GenericParameter genericParameter in method.GenericParameters)
                    {
                        sanitized += SanitizeName(genericParameter);
                    }
                }
            }

            if (type.HasGenericParameters)
            {
                foreach (GenericParameter genericParameter in type.GenericParameters)
                {
                    sanitized += SanitizeName(genericParameter);
                }
            }
        }

        foreach (TypeReference reference in module.GetTypeReferences())
        {
            sanitized += SanitizeName(reference);
        }

        foreach (MemberReference reference in module.GetMemberReferences())
        {
            sanitized += reference switch
            {
                MethodReference method => SanitizeName(method),
                FieldReference field => SanitizeName(field),
                _ => 0,
            };
        }

        // ---- 2 + 3. repair what still does not resolve ------------------------------
        var definitions = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (TypeDefinition type in AllTypes(module))
        {
            if (!definitions.ContainsKey(type.FullName))
            {
                definitions.Add(type.FullName, type);
            }
        }

        int rescoped = 0;
        int redirected = 0;
        var unresolved = new List<string>();

        foreach (TypeReference reference in module.GetTypeReferences())
        {
            if (definitions.TryGetValue(reference.FullName, out TypeDefinition? definition))
            {
                string scope = reference.Scope?.Name ?? string.Empty;
                bool wrongScope = reference.Scope is ModuleDefinition == false;
                if (wrongScope || reference.DeclaringType is not null)
                {
                    if (definition.DeclaringType is not null)
                    {
                        reference.DeclaringType = definition.DeclaringType;
                    }
                    else
                    {
                        reference.DeclaringType = null;
                        reference.Scope = module;
                    }

                    reference.Namespace = definition.Namespace;
                    reference.Name = definition.Name;
                    rescoped++;
                }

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

            unresolved.Add($"{reference.FullName} (scope={reference.Scope?.Name ?? "?"})");
            if (unresolved.Count <= 15)
            {
                Console.WriteLine($"  {fileName}: UNRESOLVED '{reference.FullName}' scope='{reference.Scope?.Name ?? "?"}' declaring='{reference.DeclaringType?.FullName ?? "-"}'");
            }

            reference.DeclaringType = null;
            reference.Namespace = "System";
            reference.Name = "Object";
            redirected++;
        }

        totalSanitized += sanitized;
        totalRescoped += rescoped;
        totalRedirected += redirected;

        Console.WriteLine($"  {fileName}: assembly='{assembly.Name.Name}' typeRefs={module.GetTypeReferences().Count} namesSanitized={sanitized} rescoped={rescoped} unresolvedPlusRedirected={redirected} rawProbeHits={rawHits}");

        if (sanitized > 0 || rescoped > 0 || redirected > 0)
        {
            string temporary = dll + ".fixed";
            assembly.Write(temporary);
            assembly.Dispose();
            assembly = null;
            File.Delete(dll);
            File.Move(temporary, dll);
            Console.WriteLine($"  {fileName}: rewritten");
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

static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition module)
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

static int SanitizeName(TypeReference type)
{
    string sanitized = Sanitize(type.Name);
    if (sanitized == type.Name)
    {
        return 0;
    }

    type.Name = sanitized;
    return 1;
}

static int SanitizeName(MethodReference method)
{
    string sanitized = Sanitize(method.Name);
    if (sanitized == method.Name)
    {
        return 0;
    }

    method.Name = sanitized;
    return 1;
}

static int SanitizeName(FieldReference field)
{
    string sanitized = Sanitize(field.Name);
    if (sanitized == field.Name)
    {
        return 0;
    }

    field.Name = sanitized;
    return 1;
}

static int SanitizeName(ParameterDefinition parameter)
{
    if (string.IsNullOrEmpty(parameter.Name))
    {
        return 0;
    }

    string sanitized = Sanitize(parameter.Name);
    if (sanitized == parameter.Name)
    {
        return 0;
    }

    parameter.Name = sanitized;
    return 1;
}

static int SanitizeName(GenericParameter parameter)
{
    string sanitized = Sanitize(parameter.Name);
    if (sanitized == parameter.Name)
    {
        return 0;
    }

    parameter.Name = sanitized;
    return 1;
}

static bool IsLegal(char character)
{
    // Keep every character that Roslyn, Unity and IL2CPP emit themselves; replace the rest.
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

static string Sanitize(string name)
{
    char[] characters = name.ToCharArray();
    bool changed = false;
    for (int i = 0; i < characters.Length; i++)
    {
        if (!IsLegal(characters[i]))
        {
            characters[i] = '_';
            changed = true;
        }
    }

    return changed ? new string(characters) : name;
}

static int CountOccurrences(byte[] haystack, string needle)
{
    byte[] pattern = System.Text.Encoding.ASCII.GetBytes(needle);
    int hits = 0;
    for (int i = 0; i <= haystack.Length - pattern.Length; i++)
    {
        bool match = true;
        for (int j = 0; j < pattern.Length; j++)
        {
            if (haystack[i + j] != pattern[j])
            {
                match = false;
                break;
            }
        }

        if (match)
        {
            hits++;
            i += pattern.Length - 1;
        }
    }

    return hits;
}
