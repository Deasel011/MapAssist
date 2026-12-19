using MapAssist.Types;
using System;
using System.Runtime.InteropServices;

namespace MapAssist.Structs
{
    [StructLayout(LayoutKind.Explicit)]
    public struct SkillList
    {
        [FieldOffset(0x0)] public IntPtr pFirstSkill; //pointer to a Skill
        [FieldOffset(0x08)] public IntPtr pLeftSkill;
        [FieldOffset(0x10)] public IntPtr pRightSkill;
        [FieldOffset(0x18)] public IntPtr pUsedSkill;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct SkillStrc
    {
        [FieldOffset(0x0)] public IntPtr SkillTxt;
        [FieldOffset(0x08)] public IntPtr pNextSkill;
        // Live-verified on D2R 3.4.95032 (PE 6ad81202-279c000, clvl 38 Warlock; d2r-map-overlay):
        // HardPoints=0x38 and tome Quantity/Charges=0x40 (unlike kwader2k/d2go's 0x40/0x48/0x50).
        [FieldOffset(0x38)] public uint HardPoints;
        [FieldOffset(0x40)] public uint Quantity;
        [FieldOffset(0x48)] public uint Charges;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct SkillTxt
    {
        [FieldOffset(0x0)] public Skill Id;
    }
}
