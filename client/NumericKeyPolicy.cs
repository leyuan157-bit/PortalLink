namespace Portal
{
    // Pure receiver policy shared by ordinary input, secure input and release cleanup.
    // Never reads or toggles either computer's NumLock/Shift state.
    internal static class NumericKeyPolicy
    {
        internal static int KeyId(int vk, int scan, bool extended)
        { return (scan > 0 ? 65536 | scan : vk) | (extended ? 131072 : 0); }
        internal static bool IsShortcutModifier(int vk)
        { return vk == 0x11 || vk == 0x12 || (vk >= 0xA2 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C; }
        internal static bool IsNumericCharacter(int value)
        { return (value >= '0' && value <= '9') || value == '.'; }
        internal static int NumericCharacter(int vk, int scan, bool extended, bool shortcutHeld)
        {
            if (extended || shortcutHeld) return 0;
            // Extended navigation keys and scan-less navigation VKs remain navigation.
            if (scan == 0) return vk >= 0x60 && vk <= 0x69 ? '0' + vk - 0x60 : vk == 0x6E ? '.' : 0;
            switch (scan)
            {
                case 0x52: return '0'; case 0x4F: return '1'; case 0x50: return '2';
                case 0x51: return '3'; case 0x4B: return '4'; case 0x4C: return '5';
                case 0x4D: return '6'; case 0x47: return '7'; case 0x48: return '8';
                case 0x49: return '9'; case 0x53: return '.'; default: return 0;
            }
        }
    }
}
