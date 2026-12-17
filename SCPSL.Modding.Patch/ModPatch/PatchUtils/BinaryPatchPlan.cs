namespace SCPSL_ModPatch.PatchUtils
{
    /// <summary>
    /// Validates every write before changing the caller's buffer.
    /// </summary>
    internal sealed class BinaryPatchPlan
    {
        const byte NOP = 144;

        readonly byte[] _image;
        readonly List<Write> _writes = new List<Write>();

        public BinaryPatchPlan(byte[] image)
        {
            _image = image;
        }

        internal static byte[] Pad(string name, byte[] data, int size)
        {
            if (data.Length == 0 || size < data.Length)
                throw new InvalidDataException($"Patch ({name}) must have nonempty data and patchSize at least its data length.");
            if (data.Length == size) return data;
            var result = new byte[size];
            data.CopyTo(result, 0);
            result.AsSpan(data.Length).Fill(NOP);
            return result;
        }

        /// <summary>
        /// Adds a patch after validating its size, bounds and overlaps.
        /// </summary>
        public void Add(string name, int offset, byte[] data, int? patchMethodIndex = null, string? source = null)
        {
            if (data.Length == 0)
                throw new InvalidDataException($"Patch ({name}) must have nonempty data.");
            if (offset < 0 || offset > _image.Length - data.Length)
                throw new InvalidDataException($"Patch ({name}) extends outside the binary.");
            foreach (Write write in _writes)
            {
                if (offset < write.Offset + write.Data.Length && write.Offset < offset + data.Length)
                    throw new InvalidDataException($"Patch ({name}) overlaps patch ({write.Name}).");
            }
            _writes.Add(new Write(name, offset, (byte[])data.Clone(), patchMethodIndex, source));
        }

        /// <summary>
        /// Applies the exact encoded bytes checked by receipt validation.
        /// </summary>
        public List<AppliedWrite> Apply()
        {
            var applied = new List<AppliedWrite>();
            foreach (Write write in _writes)
            {
                Span<byte> target = _image.AsSpan(write.Offset, write.Data.Length);
                byte[] before = target.ToArray();
                write.Data.CopyTo(target);
                applied.Add(new AppliedWrite(write.Name, write.Offset, before, write.Data, write.PatchMethodIndex, write.Source));
            }
            return applied;
        }

        private sealed record Write(string Name, int Offset, byte[] Data, int? PatchMethodIndex, string? Source);
    }

    // Capture the complete overwritten range, including NOP padding, for the PE patch record.
    internal sealed record AppliedWrite(string Method, int Offset, byte[] Before, byte[] After, int? PatchMethodIndex, string? Source);
}
