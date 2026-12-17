using System.Reflection.PortableExecutable;
using Il2CppDumper;
using SectionCharacteristics = System.Reflection.PortableExecutable.SectionCharacteristics;
using SectionHeader = System.Reflection.PortableExecutable.SectionHeader;

namespace SCPSL_ModPatch.IL2Cpp;

internal static class V39MethodMap
{
    internal readonly record struct Definition(string Image, uint Token, string Name, ulong Rva);

    public static ScriptJson Create(Metadata metadata, Il2Cpp binary, byte[] image, HashSet<string>? requested = null)
    {
        var script = new ScriptJson();
        foreach (Definition definition in ReadDefinitions(metadata, binary, image, requested))
        {
            if (definition.Rva == 0)
                continue;
            script.ScriptMethod.Add(new ScriptMethod
            {
                Name = definition.Name,
                Address = definition.Rva,
                Signature = "",
                TypeSignature = ""
            });
        }
        return script;
    }

    internal static IEnumerable<Definition> ReadDefinitions(Metadata metadata, Il2Cpp binary, byte[] image, HashSet<string>? requested = null)
    {
        using var reader = new PEReader(new MemoryStream(image, writable: false));
        PEHeaders headers = reader.PEHeaders;
        if (binary is not PE || headers.CoffHeader.Machine != Machine.Amd64 ||
            headers.PEHeader is not { Magic: PEMagic.PE32Plus } peHeader || peHeader.ImageBase != binary.ImageBase)
            throw new InvalidDataException("IL2CPP v39 method mapping requires an AMD64 PE32+ image.");

        SectionHeader[] codeSections = headers.SectionHeaders
            .Where(section => (section.SectionCharacteristics & SectionCharacteristics.MemExecute) != 0)
            .ToArray();
        int[] imagesByType = Enumerable.Repeat(-1, metadata.typeDefs.Length).ToArray();
        var imageNames = new string[metadata.imageDefs.Length];
        var modulePointers = new ulong[imageNames.Length][];
        var seenSlots = new bool[imageNames.Length][];
        var distinctImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < imageNames.Length; i++)
        {
            Il2CppImageDefinition definition = metadata.imageDefs[i];
            string name = ReadName(metadata, definition.nameIndex);
            if (!distinctImages.Add(name) || !binary.codeGenModuleMethodPointers.TryGetValue(name, out ulong[]? pointers))
                throw new InvalidDataException($"IL2CPP v39 image '{name}' has no unique code-generation module.");
            imageNames[i] = name;
            modulePointers[i] = pointers;
            seenSlots[i] = new bool[pointers.Length];
            int count = checked((int)definition.typeCount);
            ValidateRange(definition.typeStart, count, imagesByType.Length, "image type");
            for (int j = 0; j < count; j++)
                AssignOwner(imagesByType, definition.typeStart + j, i, "image type");
        }

        int[] typesByMethod = Enumerable.Repeat(-1, metadata.methodDefs.Length).ToArray();
        int[] parents = Enumerable.Repeat(-1, metadata.typeDefs.Length).ToArray();
        for (int i = 0; i < metadata.typeDefs.Length; i++)
        {
            Il2CppTypeDefinition type = metadata.typeDefs[i];
            if (imagesByType[i] < 0)
                throw new InvalidDataException("An IL2CPP v39 type has no owning image.");
            ValidateRange(type.methodStart, type.method_count, typesByMethod.Length, "type method");
            for (int j = 0; j < type.method_count; j++)
                AssignOwner(typesByMethod, type.methodStart + j, i, "type method");
            ValidateRange(type.nestedTypesStart, type.nested_type_count, metadata.nestedTypeIndices.Length, "nested type");
            for (int j = 0; j < type.nested_type_count; j++)
            {
                int child = metadata.nestedTypeIndices[type.nestedTypesStart + j];
                if ((uint)child >= (uint)imagesByType.Length || imagesByType[child] != imagesByType[i])
                    throw new InvalidDataException("An IL2CPP v39 nested type has an invalid image owner.");
                AssignOwner(parents, child, i, "nested type");
            }
        }

        string[] typeNames = GetTypeNames(metadata, parents);
        var requestedTypes = requested?.Select(name => name.Split("$$", 2)[0]).ToHashSet(StringComparer.Ordinal);
        if (modulePointers.Sum(pointers => (long)pointers.Length) != metadata.methodDefs.Length)
            throw new InvalidDataException("IL2CPP v39 definition and native slot counts differ.");
        for (int i = 0; i < typesByMethod.Length; i++)
        {
            Il2CppMethodDefinition method = metadata.methodDefs[i];
            int type = typesByMethod[i];
            if (type < 0 || type != method.declaringType)
                throw new InvalidDataException($"IL2CPP v39 method {i} has an invalid declaring type.");
            int owner = imagesByType[type];
            int slot = (int)(method.token & 0x00FFFFFF) - 1;
            if ((method.token & 0xFF000000) != 0x06000000 ||
                (uint)slot >= (uint)modulePointers[owner].Length || seenSlots[owner][slot])
                throw new InvalidDataException($"IL2CPP v39 image '{imageNames[owner]}' has an invalid or duplicate token 0x{method.token:X8}.");
            seenSlots[owner][slot] = true;

            ulong pointer = modulePointers[owner][slot];
            ulong rva = pointer == 0 ? 0 : binary.GetRVA(pointer);
            string methodName = ReadName(metadata, method.nameIndex);
            if (pointer != 0 && !ValidPointer(codeSections, binary, pointer, rva, image.Length))
                throw new InvalidDataException($"IL2CPP v39 method '{typeNames[type]}$${methodName}' points outside executable file-backed PE data.");

            // Filter only after validating every slot, including unrequested methods.
            if (requestedTypes != null && !requestedTypes.Contains(typeNames[type])) continue;
            string name = typeNames[type] + "$$" + methodName;
            if (requested == null || requested.Contains(name))
                yield return new Definition(imageNames[owner], method.token, name, rva);
        }
    }

    private static bool ValidPointer(SectionHeader[] sections, Il2Cpp binary, ulong pointer, ulong rva, int length)
    {
        if (rva == 0) return false;
        foreach (var section in sections)
            if (ContainsCode(section, rva, length) &&
                binary.MapVATR(pointer) == (ulong)section.PointerToRawData + rva - (ulong)section.VirtualAddress)
                return true;
        return false;
    }

    private static bool ContainsCode(SectionHeader section, ulong rva, int length) =>
        section.VirtualAddress > 0 && section.PointerToRawData > 0 &&
        (long)section.PointerToRawData + section.SizeOfRawData <= length &&
        Math.Min(section.VirtualSize, section.SizeOfRawData) > 0 &&
        rva >= (ulong)section.VirtualAddress &&
        rva - (ulong)section.VirtualAddress < (ulong)Math.Min(section.VirtualSize, section.SizeOfRawData);

    private static string[] GetTypeNames(Metadata metadata, int[] parents)
    {
        var names = new string[parents.Length];
        var onPath = new bool[parents.Length];
        var path = new Stack<int>();
        for (int i = 0; i < names.Length; i++)
        {
            for (int current = i; current >= 0 && names[current] == null; current = parents[current])
            {
                if (onPath[current])
                    throw new InvalidDataException("IL2CPP v39 nested type ownership contains a cycle.");
                onPath[current] = true;
                path.Push(current);
            }
            while (path.TryPop(out int type))
            {
                Il2CppTypeDefinition definition = metadata.typeDefs[type];
                string name = ReadName(metadata, definition.nameIndex);
                string prefix = parents[type] < 0 ? ReadName(metadata, definition.namespaceIndex, allowEmpty: true) : names[parents[type]];
                if ((long)prefix.Length + name.Length > 65536)
                    throw new InvalidDataException("An IL2CPP v39 qualified type name is too long.");
                names[type] = prefix.Length == 0 ? name : prefix + "." + name;
            }
        }
        return names;
    }

    private static string ReadName(Metadata metadata, uint index, bool allowEmpty = false)
    {
        if (!metadata.TryGetStringFromIndex(index, out string name) || (!allowEmpty && name.Length == 0))
            throw new InvalidDataException($"An IL2CPP v39 name at index {index} is invalid.");
        return name;
    }

    private static void ValidateRange(int start, int count, int length, string label)
    {
        if (start < (count == 0 ? -1 : 0) || (long)start + count > length)
            throw new InvalidDataException($"An IL2CPP v39 {label} range is outside the definition table.");
    }

    private static void AssignOwner(int[] owners, int index, int owner, string label)
    {
        if (owners[index] != -1)
            throw new InvalidDataException($"An IL2CPP v39 {label} has multiple owners.");
        owners[index] = owner;
    }
}
