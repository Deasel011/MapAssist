using MapAssist.Helpers;
using MapAssist.Interfaces;
using MapAssist.Structs;
using System;
using System.Collections.Generic;

namespace MapAssist.Types
{
    public class PetEntry
    {
        public IntPtr PtrUnit { get; set; }
        public Pet Struct { get; set; }
    
        public uint UnitId => Struct.UnitId;
        public uint OwnerId => Struct.OwnerId;
        public bool IsMerc => new List<Npc> { Npc.Rogue2, Npc.Guard, Npc.IronWolf, Npc.Act5Hireling1Hand, Npc.Act5Hireling2Hand }.Contains(Struct.TxtFileNo);
        public bool IsPlayerOwned { get; set; }
    }

    public class Pets : IUpdatable<Pets>
    {
        private readonly IntPtr _pFirst;
        public List<PetEntry> List { get; } = new List<PetEntry>();

        public Pets(IntPtr pFirst)
        {
            _pFirst = pFirst;
            Update();
        }

        public Pets Update()
        {
            if (_pFirst == IntPtr.Zero) return this;

            using (ProcessContext processContext = GameManager.GetProcessContext())
            {
                IntPtr firstMember = processContext.Read<IntPtr>(_pFirst);
                if (firstMember == IntPtr.Zero) return this;

                PetEntry entry = GetNewEntry(firstMember);
                List.Add(entry);
                var guard = 0;
                while (entry.Struct.pNext != IntPtr.Zero && guard++ < 128)
                {
                    entry = GetNewEntry(entry.Struct.pNext);
                    List.Add(entry);
                }
            }
            return this;
        }

        private PetEntry GetNewEntry(IntPtr pAddress)
        {
            using (ProcessContext processContext = GameManager.GetProcessContext())
            {
                Pet pet = processContext.Read<Pet>(pAddress);
                var entry = new PetEntry
                {
                    PtrUnit = pAddress,
                    Struct = pet
                };
                return entry;
            }
        }
    }
}
