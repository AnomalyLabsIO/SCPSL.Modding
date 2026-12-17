using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Il2CppDumper
{
    public class BinaryStream : IDisposable
    {
        public double Version;
        public bool Is32Bit;
        public ulong ImageBase;
        private readonly Stream stream;
        private readonly BinaryReader reader;
        private readonly BinaryWriter writer;
        private readonly Dictionary<(Type Type, double Version), FieldInfo[]> layouts = new();

        public BinaryStream(Stream input)
        {
            stream = input;
            reader = new BinaryReader(stream, Encoding.UTF8, true);
            writer = new BinaryWriter(stream, Encoding.UTF8, true);
        }

        public bool ReadBoolean() => reader.ReadBoolean();

        public byte ReadByte() => reader.ReadByte();

        public byte[] ReadBytes(int count) => reader.ReadBytes(count);

        public sbyte ReadSByte() => reader.ReadSByte();

        public short ReadInt16() => reader.ReadInt16();

        public ushort ReadUInt16() => reader.ReadUInt16();

        public int ReadInt32() => reader.ReadInt32();

        public uint ReadUInt32() => reader.ReadUInt32();

        public long ReadInt64() => reader.ReadInt64();

        public ulong ReadUInt64() => reader.ReadUInt64();

        public float ReadSingle() => reader.ReadSingle();

        public double ReadDouble() => reader.ReadDouble();

        public uint ReadCompressedUInt32() => reader.ReadCompressedUInt32();

        public int ReadCompressedInt32() => reader.ReadCompressedInt32();

        public uint ReadULeb128() => reader.ReadULeb128();

        public void Write(bool value) => writer.Write(value);

        public void Write(byte value) => writer.Write(value);

        public void Write(sbyte value) => writer.Write(value);

        public void Write(short value) => writer.Write(value);

        public void Write(ushort value) => writer.Write(value);

        public void Write(int value) => writer.Write(value);

        public void Write(uint value) => writer.Write(value);

        public void Write(long value) => writer.Write(value);

        public void Write(ulong value) => writer.Write(value);

        public void Write(float value) => writer.Write(value);

        public void Write(double value) => writer.Write(value);

        public ulong Position
        {
            get => (ulong)stream.Position;
            set => stream.Position = (long)value;
        }

        public ulong Length => (ulong)stream.Length;

        private object ReadPrimitive(Type type)
        {
            return type.Name switch
            {
                "Int32" => ReadInt32(),
                "UInt32" => ReadUInt32(),
                "Int16" => ReadInt16(),
                "UInt16" => ReadUInt16(),
                "Byte" => ReadByte(),
                "Int64" => ReadIntPtr(),
                "UInt64" => ReadUIntPtr(),
                _ => throw new NotSupportedException()
            };
        }

        public T ReadClass<T>(ulong addr) where T : new()
        {
            Position = addr;
            return ReadClass<T>();
        }

        public T ReadClass<T>() where T : new()
        {
            return (T)ReadClass(typeof(T));
        }

        // All binary record types are compiled into this assembly and preserved by
        // ILLink.Descriptors.xml. Recursing over Type avoids MakeGenericMethod,
        // which would require runtime generic code generation under NativeAOT.
        [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Vendored binary models and constructors are preserved by ILLink.Descriptors.xml.")]
        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Vendored binary models and fields are preserved by ILLink.Descriptors.xml.")]
        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Vendored binary models and fields are preserved by ILLink.Descriptors.xml.")]
        private object ReadClass(Type type)
        {
            if (type.IsPrimitive)
            {
                return ReadPrimitive(type);
            }
            else
            {
                var t = Activator.CreateInstance(type);
                // A parser can refine its version during registration discovery.
                // Cache the filtered fields for each layout, retaining reflection order.
                if (!layouts.TryGetValue((type, Version), out var fields))
                {
                    var enabled = new List<FieldInfo>();
                    foreach (var field in type.GetFields())
                    {
                        var versions = field.GetCustomAttributes<VersionAttribute>().ToArray();
                        if (versions.Length == 0 || versions.Any(v => Version >= v.Min && Version <= v.Max))
                            enabled.Add(field);
                    }
                    layouts.Add((type, Version), fields = enabled.ToArray());
                }
                foreach (var i in fields)
                {
                    var fieldType = i.FieldType;
                    if (fieldType.IsPrimitive)
                    {
                        i.SetValue(t, ReadPrimitive(fieldType));
                    }
                    else if (fieldType.IsEnum)
                    {
                        var e = fieldType.GetField("value__").FieldType;
                        i.SetValue(t, ReadPrimitive(e));
                    }
                    else if (fieldType.IsArray)
                    {
                        var arrayLengthAttribute = i.GetCustomAttribute<ArrayLengthAttribute>();
                        // These are the only fixed-array field types in the pinned
                        // records (PE, ELF, NSO and assembly public-key tokens).
                        // Explicit calls make both value-type instantiations AOT-visible.
                        object array = fieldType == typeof(byte[]) ? ReadClassArray<byte>(arrayLengthAttribute.Length)
                            : fieldType == typeof(ushort[]) ? ReadClassArray<ushort>(arrayLengthAttribute.Length)
                            : throw new NotSupportedException($"Unsupported fixed binary array field: {type.FullName}.{i.Name} ({fieldType}).");
                        i.SetValue(t, array);
                    }
                    else
                    {
                        i.SetValue(t, ReadClass(fieldType));
                    }
                }
                return t;
            }
        }

        public T[] ReadClassArray<T>(long count) where T : new()
        {
            if (count < 0 || count > int.MaxValue)
            {
                throw new InvalidDataException($"Invalid array element count: {count}.");
            }

            var length = (int)count;
            var t = new T[length];
            for (var i = 0; i < length; i++)
            {
                t[i] = ReadClass<T>();
            }
            return t;
        }

        public T[] ReadClassArray<T>(ulong addr, ulong count) where T : new()
        {
            if (count > int.MaxValue)
            {
                throw new InvalidDataException($"Invalid array element count: {count}.");
            }

            return ReadClassArray<T>(addr, (long)count);
        }

        public T[] ReadClassArray<T>(ulong addr, long count) where T : new()
        {
            Position = addr;
            return ReadClassArray<T>(count);
        }

        public string ReadStringToNull(ulong addr)
        {
            Position = addr;
            var bytes = new List<byte>();
            byte b;
            while ((b = ReadByte()) != 0)
                bytes.Add(b);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        public long ReadIntPtr()
        {
            return Is32Bit ? ReadInt32() : ReadInt64();
        }

        public virtual ulong ReadUIntPtr()
        {
            return Is32Bit ? ReadUInt32() : ReadUInt64();
        }

        public ulong PointerSize
        {
            get => Is32Bit ? 4ul : 8ul;
        }

        public BinaryReader Reader => reader;

        public BinaryWriter Writer => writer;

        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                reader.Dispose();
                writer.Dispose();
                stream.Close();
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
    }
}
