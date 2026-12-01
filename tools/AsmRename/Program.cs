using Mono.Cecil;

// AsmRename <pluginsDirectory>
//
// AssetRipper's DllExport* script modes copy the game's managed assemblies verbatim
// into Assets/Plugins, and every MonoBehaviour reference in the exported scenes points
// at {fileID: MD4(namespace+class), guid: MD5(assemblyFileName)}. That is exactly how
// Unity resolves scripts inside precompiled assemblies, so the DLL route is the only
// one that keeps a decompilation-heavy obfuscated project playable.
//
// The catch: Unity reserves the predefined assembly names ("Assembly-CSharp",
// "Assembly-CSharp-firstpass", "-Editor", ...) for the assemblies it compiles itself,
// and importing a plugin with one of those identities fails the project import.
//
// So we rename the identity to a dash-free name (Assembly-CSharp -> AssemblyCSharp),
// rename the plugin file, rename the .meta (keeping its GUID so nothing loses its
// script reference) and rewrite AssemblyReferences so cross-assembly links
// (Assembly-CSharp -> Assembly-CSharp-firstpass) still resolve.

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: AsmRename <pluginsDirectory>");
    return 2;
}

string directory = args[0];
if (!Directory.Exists(directory))
{
    Console.WriteLine($"AsmRename: no directory at {directory}, nothing to do");
    return 0;
}

static string? ReservedRename(string? assemblyName)
{
    if (string.IsNullOrEmpty(assemblyName))
    {
        return null;
    }

    if (!assemblyName.StartsWith("Assembly-CSharp", StringComparison.Ordinal))
    {
        return null;
    }

    string renamed = assemblyName.Replace("-", string.Empty);
    return renamed == assemblyName ? null : renamed;
}

string[] dlls = Directory.GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly);

// Pass 1: discover the identities that Unity would reject.
var renameMap = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (string dll in dlls)
{
    try
    {
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(dll);
        string? current = assembly.Name?.Name;
        string? renamed = ReservedRename(current);
        if (renamed is not null && current is not null)
        {
            renameMap[current] = renamed;
        }
    }
    catch (Exception exception)
    {
        Console.WriteLine($"AsmRename: skipped (not a managed assembly?) {Path.GetFileName(dll)}: {exception.GetType().Name}");
    }
}

if (renameMap.Count == 0)
{
    Console.WriteLine("AsmRename: no reserved assembly identities found, nothing to do");
    return 0;
}

foreach (KeyValuePair<string, string> pair in renameMap)
{
    Console.WriteLine($"AsmRename: reserved identity {pair.Key} -> {pair.Value}");
}

int failures = 0;

// Pass 2: rewrite identity + references, then move the file and its .meta.
foreach (string dll in dlls)
{
    string fileName = Path.GetFileName(dll);
    try
    {
        AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(dll);
        bool changed = false;

        string? ownName = assembly.Name?.Name;
        if (ownName is not null && renameMap.TryGetValue(ownName, out string? newOwnName))
        {
            assembly.Name!.Name = newOwnName;
            changed = true;
        }

        foreach (AssemblyNameReference reference in assembly.MainModule.AssemblyReferences)
        {
            if (reference.Name is not null && renameMap.TryGetValue(reference.Name, out string? newReferenceName))
            {
                reference.Name = newReferenceName;
                changed = true;
            }
        }

        if (!changed)
        {
            assembly.Dispose();
            continue;
        }

        string finalName = renameMap.TryGetValue(ownName ?? string.Empty, out string? renamed) ? renamed : ownName!;
        string targetPath = Path.Combine(directory, finalName + ".dll");
        string temporaryPath = targetPath + ".tmp";

        assembly.Write(temporaryPath);
        assembly.Dispose();

        File.Delete(dll);
        File.Move(temporaryPath, targetPath, overwrite: true);

        string oldMeta = dll + ".meta";
        string newMeta = targetPath + ".meta";
        if (File.Exists(oldMeta))
        {
            if (File.Exists(newMeta))
            {
                File.Delete(newMeta);
            }

            File.Move(oldMeta, newMeta);
            Console.WriteLine($"AsmRename: {fileName} -> {Path.GetFileName(targetPath)} (GUID preserved via .meta)");
        }
        else
        {
            Console.WriteLine($"AsmRename: {fileName} -> {Path.GetFileName(targetPath)} (WARNING: no .meta found, script references will break)");
        }
    }
    catch (Exception exception)
    {
        failures++;
        Console.WriteLine($"AsmRename: FAILED on {fileName}: {exception.Message}");
    }
}

Console.WriteLine($"AsmRename: done, {renameMap.Count} identity(ies) renamed, {failures} failure(s)");
return failures == 0 ? 0 : 1;
