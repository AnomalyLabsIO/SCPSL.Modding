using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SCPSL_ModPatch
{
    public struct GameVersion
    {
        public byte major = 0;
        public byte minor = 0;
        public byte revision = 0;
        public VersionType? type = 0;

        // Legacy release identities have no equivalent to the modern version-type byte.
        public GameVersion(byte major, byte minor, byte revision)
        {
            this.major = major;
            this.minor = minor;
            this.revision = revision;
            type = null;
        }

        public GameVersion(byte major, byte minor, byte revision, byte type)
        {
            this.major = major;
            this.minor = minor;
            this.revision = revision;
            this.type = (VersionType)type;
        }

        public GameVersion(string versionStr, VersionType type, char separator = '.')
        {
            string[] version = versionStr.Split(separator);
            if (version.Length != 3)
            {
                throw new Exception("Invalid version.");
            }
            if (!byte.TryParse(version[0], out major))
            {
                throw new Exception("Invalid major number. Value must be from 0 to 255.");
            }
            if (!byte.TryParse(version[1], out minor))
            {
                throw new Exception("Invalid minor number. Value must be from 0 to 255.");
            }
            if (!byte.TryParse(version[2], out revision))
            {
                throw new Exception("Invalid revision number. Value must be from 0 to 255.");
            }
            this.type = type;
        }

        public override string ToString()
        {
            return $"{major}.{minor}.{revision}";
        }

        internal static VersionType DecodeNativeType(byte value, bool hasDemoBuildTypes)
        {
            if (value > (hasDemoBuildTypes ? 10 : 8))
                throw new InvalidDataException($"Unknown native game build type {value}.");
            if (!hasDemoBuildTypes || value < 7)
                return (VersionType)value;
            return value switch
            {
                7 => VersionType.PrivateBetaDemo,
                8 => VersionType.PrivateBetaDemoRC,
                9 => VersionType.Development,
                _ => VersionType.Nightly
            };
        }

        internal static byte EncodeNativeType(VersionType value, bool hasDemoBuildTypes)
        {
            if (!Enum.IsDefined(typeof(VersionType), value) ||
                (!hasDemoBuildTypes && value is VersionType.PrivateBetaDemo or VersionType.PrivateBetaDemoRC))
                throw new InvalidDataException("This build type is not supported by the selected game's version layout.");
            if (!hasDemoBuildTypes) return (byte)value;
            return value switch
            {
                VersionType.PrivateBetaDemo => 7,
                VersionType.PrivateBetaDemoRC => 8,
                VersionType.Development => 9,
                VersionType.Nightly => 10,
                _ => (byte)value
            };
        }

        public enum VersionType : byte
        {
            Release,
            PublicRC,
            PublicBeta,
            PrivateRC,
            PrivateRCStreamingForbidden,
            PrivateBeta,
            PrivateBetaStreamingForbidden,
            Development,
            Nightly,
            // Semantic values preserve the pre-15.0 API. Native encoding is profile-dependent.
            PrivateBetaDemo,
            PrivateBetaDemoRC
        }
    }
}
