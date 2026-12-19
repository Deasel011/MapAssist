using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MapAssist.Types
{
    enum PlayerClasses : uint
    {
        PCLASS_AMAZON = 0,
        PCLASS_SORCERESS = 1,
        PCLASS_NECROMANCER = 2,
        PCLASS_PALADIN = 3,
        PCLASS_BARBARIAN = 4,
        PCLASS_DRUID = 5,
        PCLASS_ASSASSIN = 6,
        PCLASS_WARLOCK = 7,
        PCLASS_EVILFORCE = 8,
        PCLASS_INVALID = 8,
        NUMBER_OF_PLAYERCLASSES = 8,
    };
}
