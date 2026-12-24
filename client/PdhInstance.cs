namespace RaidOverlay
{
    /// <summary>
    /// Reads Windows' GPU counter names in place, without creating strings. Examples:
    /// "luid_0x00000000_0x0000D3F2_phys_0" and
    /// "pid_1234_luid_0x00000000_0x0000D3F2_phys_0_eng_3_engtype_3D".
    /// </summary>
    internal static unsafe class PdhInstance
    {
        private const int EnginesPerGpu = 64;
        private const int MaxPhys = 4;
        public const int EngineSlots = EnginesPerGpu * MaxPhys;

        /// <summary>engine is a slot number from 0 to EngineSlots - 1, or -1 when the name has no engine.</summary>
        public static bool TryParse(char* name, out ulong luid, out int engine)
        {
            luid = 0;
            engine = -1;
            char* p = Skip(name, "luid_0x");
            if (p == null || !Hex(ref p, out uint high)) return false;
            if (p[0] != '_' || p[1] != '0' || (p[2] != 'x' && p[2] != 'X')) return false;
            p += 3;
            if (!Hex(ref p, out uint low)) return false;
            luid = ((ulong)high << 32) | low;

            char* q = Skip(p, "phys_");
            int phys = 0;
            if (q != null && !Number(ref q, out phys)) return true;
            q = Skip(p, "_eng_");
            if (q == null || !Number(ref q, out int eng)) return true;
            if (phys < MaxPhys && eng < EnginesPerGpu) engine = phys * EnginesPerGpu + eng;
            return true;
        }

        /// <summary>Finds text and returns the position just after it, or null.</summary>
        private static char* Skip(char* s, string text)
        {
            if (s == null) return null;
            for (; *s != '\0'; s++)
            {
                int i = 0;
                while (i < text.Length && Lower(s[i]) == text[i]) i++;
                if (i == text.Length) return s + i;
            }
            return null;
        }

        private static char Lower(char c) => c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;

        private static bool Hex(ref char* p, out uint value)
        {
            value = 0;
            int digits = 0;
            for (; digits < 8; digits++, p++)
            {
                char c = Lower(*p);
                if (c >= '0' && c <= '9') value = value * 16 + (uint)(c - '0');
                else if (c >= 'a' && c <= 'f') value = value * 16 + (uint)(c - 'a' + 10);
                else break;
            }
            return digits > 0;
        }

        private static bool Number(ref char* p, out int value)
        {
            value = 0;
            int digits = 0;
            for (; digits < 6 && *p >= '0' && *p <= '9'; digits++, p++) value = value * 10 + (*p - '0');
            return digits > 0;
        }
    }
}
