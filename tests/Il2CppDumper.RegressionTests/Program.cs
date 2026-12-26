using Il2CppDumper;

// Binary fixtures are written independently of Metadata.SizeOf and the production readers.
var passed = 0;
void Check(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
    passed++;
}

foreach (var width in new[] { 1, 2, 4 })
foreach (var withAdjustor in new[] { false, true })
{
    Check($"v108 packed tables, width {width}, adjustor {withAdjustor}", () =>
    {
        using var metadata = Parse(PackedFixture(width, withAdjustor).Build());
        Equal(3, metadata.rgctxEntries.Length);
        Equal(2, (int)metadata.rgctxEntries[0].type);
        Equal(0x01020304UL, metadata.rgctxEntries[0]._data);
        Equal(6, (int)metadata.rgctxEntries[1].type);
        Equal(0x10203040UL, metadata.rgctxEntries[1]._data);
        Equal(8, (int)metadata.rgctxEntries[2].type);
        Equal(0xFFFFFFFFUL, metadata.rgctxEntries[2]._data);
        Equal(17, metadata.invokerIndices[0]);
        Equal(-1, metadata.invokerIndices[1]);
        for (var i = 0; i < 3; i++)
        {
            var method = metadata.genericMethodFunctionsDefinitions[i];
            Equal(i, method.genericMethodIndex);
            Equal(40 + i, method.indices.methodIndex);
            Equal(i == 2 ? -1 : 20 + i, method.indices.invokerIndex);
        }
        if (withAdjustor)
        {
            var method = metadata.genericMethodFunctionsDefinitionsWithAdjustor.Single();
            Equal(2, method.genericMethodIndex);
            Equal(42, method.methodIndex);
            Equal(-1, method.invokerIndex);
            Equal(0, method.adjustorThunkIndex);
        }
    });
}

Check("truncated RGCTX section is diagnosed before reading", () =>
{
    var bytes = PackedFixture(2, true).Build();
    Reject(bytes[..^1], "outside the file");
});

Check("inconsistent RGCTX count is rejected", () =>
{
    var fixture = PackedFixture(2, true);
    var bytes = fixture.Build();
    WriteInt(bytes, fixture.HeaderOffset("rgctxValues") + 8, 4);
    Reject(bytes, "unsupported layout");
});

Check("out of range section offset is rejected", () =>
{
    var fixture = PackedFixture(2, true);
    var bytes = fixture.Build();
    WriteInt(bytes, fixture.HeaderOffset("rgctxValues"), int.MaxValue);
    Reject(bytes, "outside the file");
});

Check("fractional generic table stride is rejected", () =>
{
    var fixture = PackedFixture(2, true);
    var bytes = fixture.Build();
    WriteInt(bytes, fixture.HeaderOffset("genericMethodFunctionsDefinitions") + 4, 14);
    Reject(bytes, "Invalid metadata section");
});

foreach (var withModuleToken in new[] { false, true })
{
    Check($"v39 assembly stride, module token {withModuleToken}", () =>
    {
        var fixture = new Fixture(39);
        fixture.Add("assemblies", 2, writer =>
        {
            for (var i = 0; i < 2; i++)
            {
                writer.Write(i); // image index
                writer.Write(0x20000001U + (uint)i);
                writer.Write(-1); // unused custom attribute index
                writer.Write(0); // referenced assembly start/count
                writer.Write(0);
                writer.Write((uint)(100 + i)); // assembly name index
                writer.Write(new byte[44]); // remaining name fields and public key token
                if (withModuleToken)
                    writer.Write(0x00000001U + (uint)i);
            }
        });
        using var metadata = Parse(fixture.Build());
        Equal(2, metadata.assemblyDefs.Length);
        Equal(1, metadata.assemblyDefs[1].imageIndex);
        Equal(101U, metadata.assemblyDefs[1].aname.nameIndex);
        Equal(withModuleToken ? 2U : 0U, metadata.assemblyDefs[1].moduleToken);
    });
}

foreach (var version in new[] { 38, 104, 105, 106, 107, 110, 112 })
{
    Check($"empty v{version} sections", () =>
    {
        using var metadata = Parse(new Fixture(version).Build());
        Equal((double)version, metadata.Version);
        Equal(0, metadata.methodDefs.Length);
    });
}

foreach (var version in new[] { 38, 39, 104, 105, 106, 107, 108, 109, 110, 111 })
{
    Check($"v{version} keeps inline method and parameter types", () =>
    {
        var fixture = new Fixture(version);
        fixture.Add("interfaceOffsets", 1, w => w.Write(new byte[6]));
        fixture.Add("methods", 1, w =>
        {
            w.Write(15U);
            w.Write((byte)0);
            w.Write((ushort)310);
            w.Write(0x08000009);
            WriteIndex(w, 0, version == 38 ? 4 : 1);
            w.Write(byte.MaxValue);
            if (version < 110) w.Write(0x06000002U);
            w.Write((ushort)0x96);
            w.Write((ushort)0x4100);
            w.Write(ushort.MaxValue);
            w.Write((ushort)1);
        });
        fixture.Add("parameters", 1, w =>
        {
            w.Write(42U);
            w.Write(0x0800000AU);
            w.Write((ushort)520);
        });
        using var metadata = Parse(fixture.Build());
        var method = metadata.methodDefs.Single();
        Equal(310, method.returnType);
        Equal(0x08000009, method.returnParameterToken);
        Equal(version < 110 ? 0x06000002U : 0U, method.token);
        Equal((ushort)0x4100, method.iflags);
        Equal((ushort)1, method.parameterCount);
        Equal(520, metadata.parameterDefs.Single().typeIndex);
        Equal(0x0800000AU, metadata.parameterDefs.Single().token);
    });
}

Check("v112 shared signatures retain separate parameter names and tokens", () =>
{
    using var metadata = Parse(SignatureFixture().Build());
    Equal(1, metadata.header.typeExplicitSizes.count);
    Equal(2, metadata.methodDefs.Length);
    Equal(310, metadata.methodDefs[0].returnType);
    Equal((ushort)1, metadata.methodDefs[1].parameterCount);
    Equal((ushort)0x100, metadata.methodDefs[0].iflags);
    Equal(0x08000001, metadata.methodDefs[0].returnParameterToken);
    Equal(310, metadata.parameterDefs[0].typeIndex);
    Equal(520, metadata.parameterDefs[1].typeIndex);
    Equal(520, metadata.parameterDefs[2].typeIndex);
    Equal(42U, metadata.parameterDefs[2].nameIndex);
    Equal(0x08000003U, metadata.parameterDefs[2].token);
});

Check("v112 signature offset must stay inside methodSigs", () =>
    Reject(SignatureFixture(5).Build(), "Invalid methodSigs offset"));

Check("v112 truncated signature cannot consume the next section", () =>
{
    var fixture = SignatureFixture();
    var bytes = fixture.Build();
    WriteInt(bytes, fixture.HeaderOffset("methodSigs") + 4, 4);
    Reject(bytes, "Invalid methodSigs parameter count");
});

Check("v112 parameter range cannot extend past the name table", () =>
    Reject(SignatureFixture(secondStart: 3).Build(), "Invalid parameter range"));

Check("v112 stripped parameter names keep the original indices intact", () =>
{
    using var metadata = Parse(SignatureFixture(secondStart: byte.MaxValue).Build());
    Equal(1, metadata.methodDefs[0].parameterStart);
    Equal(3, metadata.methodDefs[1].parameterStart);
    Equal(42U, metadata.parameterDefs[2].nameIndex);
    Equal(520, metadata.parameterDefs[3].typeIndex);
    Equal(string.Empty, metadata.GetStringFromIndex(metadata.parameterDefs[3].nameIndex));
});

foreach (var width in new[] { 1, 2, 4 })
{
    Check($"v112 nonzero signature offset and 128 parameters, width {width}", () =>
    {
        var fixture = new Fixture(112);
        fixture.Add("interfaceOffsets", 1, w => w.Write(new byte[width + 4]));
        fixture.Add("methodSigs", 2, w =>
        {
            WriteIndex(w, 1, width);
            w.Write((byte)0);
            WriteIndex(w, 2, width);
            w.Write((byte)0x80);
            w.Write((byte)0x80);
            for (var i = 0; i < 128; i++) WriteIndex(w, i + 3, width);
        });
        fixture.Add("methods", 2, w =>
        {
            foreach (var offset in new[] { 0, width + 1 })
            {
                w.Write(0U);
                w.Write((byte)0);
                w.Write(offset == 0 ? byte.MaxValue : (byte)0);
                w.Write(byte.MaxValue);
                w.Write(new byte[6]); // flags, iflags, slot
                w.Write(offset);
            }
        });
        fixture.Add("parameters", 128, w => w.Write(new byte[128 * 4]));
        using var metadata = Parse(fixture.Build());
        Equal(-1, metadata.methodDefs[0].parameterStart);
        Equal((ushort)0, metadata.methodDefs[0].parameterCount);
        Equal(2, metadata.methodDefs[1].returnType);
        Equal((ushort)128, metadata.methodDefs[1].parameterCount);
        Equal(130, metadata.parameterDefs[127].typeIndex);
    });
}

foreach (var prefix in new byte[] { 0x80, 0xC0, 0xE8 })
{
    Check($"v112 rejects truncated or invalid parameter count 0x{prefix:X}", () =>
    {
        var fixture = SignatureFixture();
        var bytes = fixture.Build();
        var header = fixture.HeaderOffset("methodSigs");
        var start = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(header));
        bytes[start + 2] = prefix;
        WriteInt(bytes, header + 4, 3);
        Reject(bytes, "Invalid methodSigs parameter count");
    });
}

Check("attribute constructor decoding follows metadata version", () =>
{
    using var oldMetadata = Parse(new Fixture(39).Build());
    using var newMetadata = Parse(new Fixture(108).Build());
    Equal(123U, oldMetadata.GetAttributeCtorMethodIndex(123));
    Equal(123U, newMetadata.GetAttributeCtorMethodIndex((2U << 29) | (123U << 1) | 1));
    Equal((uint)Il2CppMetadataUsage.kIl2CppMetadataUsageMethodRef,
        newMetadata.GetEncodedIndexTypeForVersion((5U << 29) | (123U << 1) | 1));
});

Check("new enum signatures use parentIndex", () =>
{
    using var metadata = Parse(new Fixture(108).Build());
    Equal(17, metadata.GetEnumElementTypeIndex(new Il2CppTypeDefinition { elementTypeIndex = 0, parentIndex = 17 }));
});

ElfRelocationTests.Run(Check);

if (args.Length > 0)
{
    Check("real v108 sample", () =>
    {
        using var metadata = Parse(File.ReadAllBytes(args[0]));
        Equal(108d, metadata.Version);
        Equal(88, metadata.imageDefs.Length);
        Equal(15412, metadata.typeDefs.Length);
        Equal(106326, metadata.methodDefs.Length);
        Equal(19350, metadata.rgctxEntries.Length);
        Equal(166787, metadata.genericMethodFunctionsDefinitions.Length);
        Equal(2, (int)metadata.rgctxEntries[0].type);
        Equal(0xCBB2UL, metadata.rgctxEntries[0]._data);
    });
}
if (args.Length > 1)
{
    Check("real v112 sample", () =>
    {
        using var metadata = Parse(File.ReadAllBytes(args[1]));
        Equal(112d, metadata.Version);
        Equal(138, metadata.imageDefs.Length);
        Equal(18652, metadata.typeDefs.Length);
        Equal(124776, metadata.methodDefs.Length);
        Equal(32705, metadata.methodDefs.Select(m => m.methodSigOffset).Distinct().Count());
        Equal(132526, metadata.methodDefs.Sum(m => (int)m.parameterCount));
        Equal(3, metadata.generatedMethodTokens.Length);
        Equal(0, metadata.methodDefs.Count(m => m.token == 0 || m.returnType < 0));
    });
}
Console.WriteLine($"{passed} regression checks passed.");

static Metadata Parse(byte[] bytes) => new(new MemoryStream(bytes));

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}.");
}

static void Reject(byte[] bytes, string message)
{
    try
    {
        using var metadata = Parse(bytes);
    }
    catch (InvalidDataException ex) when (ex.Message.Contains(message))
    {
        return;
    }
    throw new Exception($"Expected InvalidDataException containing '{message}'.");
}

static void WriteInt(byte[] bytes, int offset, int value) =>
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, 4), value);

static void WriteIndex(BinaryWriter writer, int value, int width)
{
    if (width == 1) writer.Write(unchecked((byte)value));
    else if (width == 2) writer.Write(unchecked((ushort)value));
    else writer.Write(value);
}

static Fixture SignatureFixture(int offset = 0, byte secondStart = 2)
{
    var fixture = new Fixture(112);
    fixture.Add("interfaceOffsets", 1, w => w.Write(new byte[6])); // 16-bit type indices
    fixture.Add("typeExplicitSizes", 1, w => w.Write(new byte[5]));
    fixture.Add("methodSigs", 1, w =>
    {
        w.Write((ushort)310);
        w.Write((byte)1);
        w.Write((ushort)520);
    });
    fixture.Add("methods", 2, w =>
    {
        for (var i = 0; i < 2; i++)
        {
            w.Write(i);
            w.Write((byte)0); // declaring type
            w.Write(i == 0 ? (byte)1 : secondStart);
            w.Write(byte.MaxValue); // no generic container
            w.Write((ushort)0);
            w.Write((ushort)(i == 0 ? 0x4100 : 0));
            w.Write(ushort.MaxValue);
            w.Write(offset);
        }
    });
    fixture.Add("parameters", 3, w => { w.Write(0); w.Write(21); w.Write(42); });
    return fixture;
}

static Fixture PackedFixture(int width, bool withAdjustor)
{
    var fixture = new Fixture(108);
    fixture.Add("methodSpecs", 3, writer =>
    {
        for (var i = 0; i < 3; i++)
        {
            writer.Write((byte)0); // one-byte method definition index
            writer.Write(-1); // no class or method instantiation
            writer.Write(-1);
        }
    });
    fixture.Add("genericMethodFunctionsDefinitions", 3, writer =>
    {
        for (var i = 0; i < 3; i++)
        {
            writer.Write((byte)i);
            WriteIndex(writer, 40 + i, width);
            WriteIndex(writer, i == 2 ? -1 : 20 + i, width);
        }
    });
    if (withAdjustor)
        fixture.Add("genericMethodFunctionsDefinitionsWithAdjustor", 1, writer =>
        {
            writer.Write((byte)2);
            WriteIndex(writer, 42, width);
            WriteIndex(writer, -1, width);
            writer.Write((byte)0);
        });
    fixture.Add("invokerIndices", 2, writer =>
    {
        WriteIndex(writer, 17, width);
        WriteIndex(writer, -1, width);
    });
    fixture.Add("rgctxValues", 3, writer =>
    {
        writer.Write((byte)2); writer.Write(0x01020304U);
        writer.Write((byte)6); writer.Write(0x10203040U);
        writer.Write((byte)8); writer.Write(uint.MaxValue);
    });
    return fixture;
}

sealed class Fixture
{
    private readonly int version;
    private readonly List<string> sections = new()
    {
        "stringLiterals", "stringLiteralData", "strings", "events", "properties", "methods",
        "parameterDefaultValues", "fieldDefaultValues", "fieldAndParameterDefaultValueData",
        "fieldMarshaledSizes", "parameters", "fields", "genericParameters", "genericParameterConstraints",
        "genericContainers", "nestedTypes", "interfaces", "vtableMethods", "interfaceOffsets", "typeDefinitions"
    };
    private readonly Dictionary<string, (int Count, byte[] Data)> data = new();

    public Fixture(int version)
    {
        this.version = version;
        if (version == 112) sections.Insert(5, "methodSigs");
        if (version >= 104) sections.Add("typeInlineArrays");
        if (version == 112) sections.Add("typeExplicitSizes");
        sections.AddRange(new[] { "images", "assemblies", "fieldRefs", "referencedAssemblies", "attributeData",
            "attributeDataRanges", "unresolvedIndirectCallParameterTypes", "unresolvedIndirectCallParameterRanges",
            "windowsRuntimeTypeNames", "windowsRuntimeStrings", "exportedTypeDefinitions" });
        if (version >= 108) sections.AddRange(new[] { "methodSpecsOnGenericType", "genericMethodSpecsOnType",
            "methodSpecs", "genericMethodFunctionsDefinitions", "genericMethodFunctionsDefinitionsWithAdjustor",
            "invokerIndices", "rgctxRanges", "rgctxValues", "staticConstructorTypeIndices" });
        if (version >= 110) sections.AddRange(new[] { "generatedMethodTypeInfos", "generatedMethodTokens" });
    }

    public int HeaderOffset(string section) => 8 + sections.IndexOf(section) * 12;

    public void Add(string section, int count, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        data.Add(section, (count, stream.ToArray()));
    }

    public byte[] Build()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0xFAB11BAFU);
        writer.Write(version);
        var offset = 8 + sections.Count * 12;
        foreach (var section in sections)
        {
            var entry = data.GetValueOrDefault(section, (0, Array.Empty<byte>()));
            writer.Write(offset);
            writer.Write(entry.Item2.Length);
            writer.Write(entry.Item1);
            offset += entry.Item2.Length;
        }
        foreach (var section in sections)
            if (data.TryGetValue(section, out var entry)) writer.Write(entry.Data);
        return stream.ToArray();
    }
}
