// See https://aka.ms/new-console-template for more information

using MapAssist.Helpers;
using MapAssist.Structs;
using MapAssist.Types;
using Spectre.Console;
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Text;
using Session = MapAssist.Types.Session;
using UnitAny = MapAssist.Structs.UnitAny;

// ReSharper disable SuggestVarOrType_SimpleTypes

// ReSharper disable SuggestVarOrType_Elsewhere

Dictionary<int, IntPtr> _UnitHashTableOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _ExpansionCheckOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _GameNameOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _MenuDataOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _RosterDataOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _InteractedNpcOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _LastHoverDataOffset = new Dictionary<int, IntPtr>();
Dictionary<int, IntPtr> _PetsOffsetOffset = new Dictionary<int, IntPtr>();

AnsiConsole.MarkupLine("[bold green]D2MemScanner[/] - [bold yellow]v{0}[/]",
    typeof(Program).Assembly.GetName().Version);
var d2rProcesses = Process.GetProcessesByName("D2R");
AnsiConsole.MarkupLine($"Found [bold yellow]{d2rProcesses.Length}[/] Diablo II: Resurrected processes");
if (d2rProcesses.Length == 0)
{
    AnsiConsole.MarkupLine("[bold red]No Diablo II: Resurrected process found. Please launch D2R first.[/]");
    Environment.Exit(1);
    return;
}
if (d2rProcesses.Length > 1)
{
    AnsiConsole.MarkupLine("Multiple Diablo II: Resurrected processes found, please close all but one");
    Environment.Exit(0);
    return;
}

var PID = d2rProcesses.First().Id;
_UnitHashTableOffset[PID] = IntPtr.Zero;
_ExpansionCheckOffset[PID] = IntPtr.Zero;
_GameNameOffset[PID] = IntPtr.Zero;
_MenuDataOffset[PID] = IntPtr.Zero;
_RosterDataOffset[PID] = IntPtr.Zero;
_InteractedNpcOffset[PID] = IntPtr.Zero;
_LastHoverDataOffset[PID] = IntPtr.Zero;
_PetsOffsetOffset[PID] = IntPtr.Zero;

AnsiConsole.MarkupLine($"Found Diablo II: Resurrected process with PID [bold yellow]{PID}[/]");


var res = AnsiConsole.Prompt(
    new SelectionPrompt<string>()
        .AddChoices("TestAll", "DataScan (UnitHashTable + Roster + Pets)", "GuidedMenuData (.data)", "GameName", "UnitHashTable (Legacy)", "MenuData (Legacy)")
        .Title("Select a mode")
        .PageSize(8));

switch (res)
{
    case "GameName":
        GetGameName(PID);
        break;
    case "UnitHashTable (Legacy)":
        GetUnitHashTable(PID);
        break;
    case "DataScan (UnitHashTable + Roster + Pets)":
        RunDataStructuralScan(PID);
        break;
    case "GuidedMenuData (.data)":
        RunGuidedMenuDataScan(PID);
        break;
    case "TestAll":
        RunTestAll(PID);
        break;
    case "MenuData (Legacy)":
        GetMenuData(PID);
        break;
    default:
        break;
}

AnsiConsole.Prompt(new TextPrompt<string>("Press Enter to exit").AllowEmpty());

void RunTestAll(int pid1)
{
using (var processContext = new ProcessContext(Process.GetProcessById(pid1)))
{
    GameManager.SetProcessContext(processContext);

    var pid = processContext.ProcessId;
    AnsiConsole.MarkupLine($"D2R.exe version: [bold yellow]{processContext.VersionLabel}[/], base=0x{processContext.BaseAddr.ToInt64():X}, size=0x{processContext.ModuleSize:X}");
    if (processContext.TryGetSectionRange(".data", out var dataVa, out var dataLen))
    {
        AnsiConsole.MarkupLine($".data section: 0x{dataVa:X} + 0x{dataLen:X}");
    }

    var dataBuf = processContext.ReadDataSectionMemory(out var dataStartRva);
    var buffer = processContext.ReadModuleMemory();

    void ReportOffset(string label, IntPtr addr, string source = "")
    {
        if (addr == IntPtr.Zero)
        {
            AnsiConsole.MarkupLine($"[bold red]NOT FOUND[/] {label}");
        }
        else
        {
            var tag = string.IsNullOrEmpty(source) ? "" : $" ({source})";
            AnsiConsole.MarkupLine($"Found offset {label} [bold green]0x{addr.ToInt64() - processContext.BaseAddr.ToInt64():X}[/]{tag}");
        }
    }

    HashSet<uint> playerIds = new HashSet<uint>();
    Dictionary<uint, uint> monsterTxtById = new Dictionary<uint, uint>();

    if (_UnitHashTableOffset[pid] == IntPtr.Zero)
    {
        var source = "static";
        _UnitHashTableOffset[pid] = processContext.GetStaticUnitHashtableOffset();
        if (_UnitHashTableOffset[pid] == IntPtr.Zero && processContext.TryFindUnitHashTableInData(dataBuf, dataStartRva, out var dataUnitAddr, out playerIds, out monsterTxtById))
        {
            _UnitHashTableOffset[pid] = dataUnitAddr;
            source = ".data scan";
        }
        if (_UnitHashTableOffset[pid] == IntPtr.Zero)
        {
            _UnitHashTableOffset[pid] = processContext.GetUnitHashtableOffset(buffer);
            source = "AOB";
        }
        ReportOffset(nameof(_UnitHashTableOffset), _UnitHashTableOffset[pid], source);
        if (_UnitHashTableOffset[pid] != IntPtr.Zero)
        {
            var unitHashTable = processContext.Read<UnitHashTable>(IntPtr.Add(_UnitHashTableOffset[pid], 0));
            var unitPlayers = unitHashTable.UnitTable.Where(ptr => ptr != IntPtr.Zero).Select(ptr => new UnitPlayer(ptr));
            AnsiConsole.MarkupLine($"Found [bold yellow]{unitPlayers.Count()}[/] player bucket heads");
            if (playerIds == null || playerIds.Count == 0)
            {
                processContext.CollectLiveUnitIds(_UnitHashTableOffset[pid], out playerIds, out monsterTxtById);
            }
        }
    }

    if (_ExpansionCheckOffset[pid] == IntPtr.Zero)
    {
        _ExpansionCheckOffset[pid] = processContext.GetExpansionOffset(buffer);
        ReportOffset(nameof(_ExpansionCheckOffset), _ExpansionCheckOffset[pid], "AOB");
    }

    if (_GameNameOffset[pid] == IntPtr.Zero)
    {
        _GameNameOffset[pid] = processContext.GetGameNameOffset(buffer);
        ReportOffset(nameof(_GameNameOffset), _GameNameOffset[pid], "AOB");

        if (_GameNameOffset[pid] != IntPtr.Zero)
        {
            var session = new Session(_GameNameOffset[pid], processContext);
            if (!string.IsNullOrEmpty(session.GameName))
                AnsiConsole.MarkupLine($"GameName: [bold yellow]{session.GameName}[/]");
        }
    }

    if (_MenuDataOffset[pid] == IntPtr.Zero)
    {
        var source = "static";
        _MenuDataOffset[pid] = processContext.GetStaticMenuDataOffset();
        if (_MenuDataOffset[pid] == IntPtr.Zero)
        {
            _MenuDataOffset[pid] = processContext.GetMenuDataOffset(buffer);
            source = "AOB";
        }
        ReportOffset(nameof(_MenuDataOffset), _MenuDataOffset[pid], source);
        if (_MenuDataOffset[pid] != IntPtr.Zero)
        {
            MapAssist.Structs.MenuData menudata = processContext.Read<MapAssist.Structs.MenuData>(_MenuDataOffset[pid]);
            AnsiConsole.MarkupLine($"InGame: [bold yellow]{menudata.InGame}[/], Map: [bold yellow]{menudata.Map}[/], Inventory: [bold yellow]{menudata.Inventory}[/], Character: [bold yellow]{menudata.Character}[/]");
        }
    }

    if (_RosterDataOffset[pid] == IntPtr.Zero)
    {
        var source = "static";
        _RosterDataOffset[pid] = processContext.GetStaticRosterDataOffset();
        if (_RosterDataOffset[pid] == IntPtr.Zero && _UnitHashTableOffset[pid] != IntPtr.Zero
            && processContext.TryFindRosterDataInData(dataBuf, dataStartRva, _UnitHashTableOffset[pid], playerIds, out var dataRosterAddr))
        {
            _RosterDataOffset[pid] = dataRosterAddr;
            source = ".data scan";
        }
        if (_RosterDataOffset[pid] == IntPtr.Zero)
        {
            _RosterDataOffset[pid] = processContext.GetRosterDataOffset(buffer);
            source = "AOB";
        }
        ReportOffset(nameof(_RosterDataOffset), _RosterDataOffset[pid], source);
    }

    if (_LastHoverDataOffset[pid] == IntPtr.Zero)
    {
        _LastHoverDataOffset[pid] = processContext.GetLastHoverObjectOffset(buffer);
        ReportOffset(nameof(_LastHoverDataOffset), _LastHoverDataOffset[pid], "AOB");
    }

    if (_InteractedNpcOffset[pid] == IntPtr.Zero)
    {
        _InteractedNpcOffset[pid] = processContext.GetInteractedNpcOffset(buffer);
        ReportOffset(nameof(_InteractedNpcOffset), _InteractedNpcOffset[pid], "AOB");
    }

    if (_PetsOffsetOffset[pid] == IntPtr.Zero)
    {
        var source = ".data scan";
        if (_UnitHashTableOffset[pid] != IntPtr.Zero
            && processContext.TryFindPetsInData(dataBuf, dataStartRva, _UnitHashTableOffset[pid], playerIds, monsterTxtById, out var dataPetsAddr))
        {
            _PetsOffsetOffset[pid] = dataPetsAddr;
        }
        if (_PetsOffsetOffset[pid] == IntPtr.Zero)
        {
            _PetsOffsetOffset[pid] = processContext.GetPetsOffset(buffer);
            source = "AOB";
        }
        ReportOffset(nameof(_PetsOffsetOffset), _PetsOffsetOffset[pid], source);
    }
}
}

void RunDataStructuralScan(int pid1)
{
    using (var processContext = new ProcessContext(Process.GetProcessById(pid1)))
    {
        AnsiConsole.MarkupLine($"Scanning .data for D2R [bold yellow]{processContext.VersionLabel}[/] (make sure you are inside a game)...");
        var dataBuf = processContext.ReadDataSectionMemory(out var dataStartRva);
        AnsiConsole.MarkupLine($"Read 0x{dataBuf.Length:X} bytes starting at RVA 0x{dataStartRva:X}");

        if (processContext.TryFindUnitHashTableInData(dataBuf, dataStartRva, out var unitAddr, out var playerIds, out var monsterTxtById))
        {
            var unitRva = unitAddr.ToInt64() - processContext.BaseAddr.ToInt64();
            AnsiConsole.MarkupLine($"[bold green]UnitHashTable[/] = 0x{unitRva:X} ({playerIds.Count} players, {monsterTxtById.Count} monsters)");

            if (processContext.TryFindRosterDataInData(dataBuf, dataStartRva, unitAddr, playerIds, out var rosterAddr))
            {
                var rosterRva = rosterAddr.ToInt64() - processContext.BaseAddr.ToInt64();
                AnsiConsole.MarkupLine($"[bold green]RosterData[/]    = 0x{rosterRva:X} (delta +0x{rosterRva - unitRva:X})");
            }
            else
            {
                AnsiConsole.MarkupLine("[bold red]RosterData[/] not found in .data");
            }

            if (processContext.TryFindPetsInData(dataBuf, dataStartRva, unitAddr, playerIds, monsterTxtById, out var petsAddr))
            {
                var petsRva = petsAddr.ToInt64() - processContext.BaseAddr.ToInt64();
                AnsiConsole.MarkupLine($"[bold green]Pets[/]          = 0x{petsRva:X} (delta 0x{petsRva - unitRva:X})");
            }
            else
            {
                AnsiConsole.MarkupLine("[bold yellow]Pets[/] not found in .data (hire a merc or cast a summon and retry)");
            }
        }
        else
        {
            AnsiConsole.MarkupLine("[bold red]UnitHashTable[/] not found in .data (ensure character is inside a game)");
        }
    }
}

void RunGuidedMenuDataScan(int pid1)
{
    using (var processContext = new ProcessContext(Process.GetProcessById(pid1)))
    {
        if (!processContext.TryGetSectionRange(".data", out var dataStartRva, out var dataLen))
        {
            AnsiConsole.MarkupLine("[bold red]Could not locate .data section from PE header.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"Guided .data MenuData scan (D2R {processContext.VersionLabel}, .data=0x{dataStartRva:X}+0x{dataLen:X})");
        bool[]? invMask = null;
        bool[]? charMask = null;
        byte[] lastSnapshot = Array.Empty<byte>();

        void Snapshot(string prompt, byte expectedInv, byte expectedChar)
        {
            AnsiConsole.Prompt(new TextPrompt<string>($"{prompt}, then press Enter").AllowEmpty());
            var data = processContext.ReadModuleRange(dataStartRva, dataLen);
            lastSnapshot = data;
            if (invMask == null || charMask == null)
            {
                invMask = new bool[data.Length];
                charMask = new bool[data.Length];
                for (var i = 0; i < data.Length; i++)
                {
                    invMask[i] = data[i] == expectedInv;
                    charMask[i] = data[i] == expectedChar;
                }
            }
            else
            {
                for (var i = 0; i < data.Length; i++)
                {
                    if (invMask[i] && data[i] != expectedInv) invMask[i] = false;
                    if (charMask[i] && data[i] != expectedChar) charMask[i] = false;
                }
            }

            var invCount = invMask.Count(b => b);
            var charCount = charMask.Count(b => b);
            AnsiConsole.MarkupLine($"  Candidates: Inventory=[bold yellow]{invCount}[/], Character=[bold yellow]{charCount}[/]");
        }

        Snapshot("In-game with ALL menus CLOSED", 0, 0);
        Snapshot("Open ONLY Inventory (I)", 1, 0);
        Snapshot("Close Inventory", 0, 0);
        Snapshot("Open ONLY Character (C)", 0, 1);
        Snapshot("Close Character", 0, 0);
        Snapshot("Open ONLY Inventory (I) again", 1, 0);
        Snapshot("Close ALL menus", 0, 0);

        if (invMask == null || charMask == null) return;

        var invRvas = Enumerable.Range(0, invMask.Length).Where(i => invMask[i]).Select(i => dataStartRva + i).ToList();
        var charRvas = Enumerable.Range(0, charMask.Length).Where(i => charMask[i]).Select(i => dataStartRva + i).ToList();

        AnsiConsole.MarkupLine("Inventory candidates: " + string.Join(", ", invRvas.Take(10).Select(r => $"0x{r:X}")));
        AnsiConsole.MarkupLine("Character candidates: " + string.Join(", ", charRvas.Take(10).Select(r => $"0x{r:X}")));

        var foundExact = false;
        foreach (var inv in invRvas)
        {
            foreach (var chr in charRvas)
            {
                if (chr == inv + 1 && inv - 1 >= dataStartRva && lastSnapshot[inv - 1 - dataStartRva] == 1)
                {
                    var menuRva = inv - 1;
                    AnsiConsole.MarkupLine($"[bold green]MenuData[/] = 0x{menuRva:X} (InGame=1 at 0x{menuRva:X}, Inventory at 0x{inv:X}, Character at 0x{chr:X})");
                    foundExact = true;
                }
            }
        }

        if (!foundExact)
        {
            var nearbyPairs = invRvas.SelectMany(inv => charRvas.Where(chr => Math.Abs(chr - inv) <= 0x40).Select(chr => (inv, chr))).ToList();
            if (nearbyPairs.Count > 0)
            {
                AnsiConsole.MarkupLine("[bold yellow]No exact MenuData layout match (Character == Inventory + 1, InGame == 1), but found nearby pairs:[/]");
                foreach (var (inv, chr) in nearbyPairs)
                {
                    var delta = chr - inv;
                    var deltaStr = delta >= 0 ? $"+0x{delta:X}" : $"-0x{Math.Abs(delta):X}";
                    AnsiConsole.MarkupLine($"  Inventory=0x{inv:X}, Character=0x{chr:X} (delta {deltaStr})");
                }
            }
            else
            {
                AnsiConsole.MarkupLine("[bold red]No matching Inventory/Character pair found in .data.[/]");
            }
        }
    }
}

void GetGameName(int pid1)
{
//Prompt for a name
    var gameName = AnsiConsole.Ask<string>("Enter the game name to search for: ");
    var previousltFoundIntPtr = IntPtr.Zero;
    if (AnsiConsole.Prompt(new ConfirmationPrompt("Do you have a previous int pointer offset?")))
    {
        previousltFoundIntPtr = IntPtr.Parse(AnsiConsole.Ask<string>("Enter the offset: "));
    }

    AnsiConsole.Status()
        .Spinner(Spinner.Known.Star)
        .SpinnerStyle(Style.Parse("green bold"))
        .Start("Finding Game Name Offset...", ctx =>
        {
            using (var processContext = new ProcessContext(Process.GetProcessById(pid1)))
            {
                var buffer = processContext.ReadModuleMemory();
                var gameNamePointer = IntPtr.Zero;
                var cancellationTokenSource = new CancellationTokenSource();
                var shownId = 0;
                var bufferPosition = 0;
                try
                {
                    var startingOffset = (previousltFoundIntPtr == IntPtr.Zero
                        ? 0
                        : (int)((previousltFoundIntPtr.ToInt64() - processContext.BaseAddr.ToInt64())));
                    Parallel.For(startingOffset, buffer.Length,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = 100, CancellationToken = cancellationTokenSource.Token
                        },
                        i =>
                        {
                            if (i > shownId)
                            {
                                shownId = i;
                                ctx.Status(
                                    $"Finding Game Name Offset... {i}/{buffer.Length} --> {Math.Floor((i / (double)buffer.Length * 100))}%");
                            }

                            var currentPointer = IntPtr.Add(processContext.BaseAddr, i);
                            try
                            {
                                var sess = processContext.Read<MapAssist.Structs.Session>(currentPointer);
                                if (Encoding.UTF8.GetString(sess.GameName)
                                    .Equals(gameName, StringComparison.InvariantCultureIgnoreCase))
                                {
                                    gameNamePointer = currentPointer;
                                    bufferPosition = i;
                                    cancellationTokenSource.Cancel();
                                }
                            }
                            catch (Exception ex)
                            {
                                AnsiConsole.MarkupLine($"[bold red]Error[/] - {ex.Message}");
                            }
                        });
                }
                catch (OperationCanceledException ex)
                {
                    AnsiConsole.MarkupLine($"Found Game Name Offset: [bold yellow]{gameNamePointer}[/]");
                }

                AnsiConsole.MarkupLine($"Found buffer position: [bold yellow]{bufferPosition}[/]");
                if (bufferPosition >= 300 && bufferPosition + 300 <= buffer.Length)
                {
                    AnsiConsole.MarkupLine($"Printing buffer area 300 before and 300 into found struct:");
                    var newBytes = new byte[300];
                    Buffer.BlockCopy(buffer, bufferPosition - 300, newBytes, 0, 300);
                    AnsiConsole.MarkupLine("Before:");
                    AnsiConsole.MarkupLine(BitConverter.ToString(newBytes));
                    Buffer.BlockCopy(buffer, bufferPosition, newBytes, 0, 300);
                    AnsiConsole.MarkupLine("After:");
                    AnsiConsole.MarkupLine(BitConverter.ToString(newBytes));
                }
            }
        });
}

void GetUnitHashTable(int pid1)
{
    var @class = AnsiConsole.Prompt(
    //     new ConfirmationPrompt("Confirm when you are close to Charsi in Act 1."));
    
    // var previouslyFoundCharsiPtr = IntPtr.Zero;
    // if (AnsiConsole.Prompt(new ConfirmationPrompt("Do you have a previous int pointer offset for Charsi?")))
    // {
    //     previouslyFoundCharsiPtr = IntPtr.Parse(AnsiConsole.Ask<string>("Enter the offset: "));
    // }    
    // var previouslyUnitHashTablePtr = IntPtr.Zero;
    // if (AnsiConsole.Prompt(new ConfirmationPrompt("Do you have a previous int pointer offset the HashTable?")))
    // {
    //     previouslyUnitHashTablePtr = IntPtr.Parse(AnsiConsole.Ask<string>("Enter the offset: "));
    // }
        new SelectionPrompt<string>()
            .AddChoices("Amazon", "Assassin", "Barbarian", "Druid", "Necromancer", "Paladin", "Sorceress", "Warlock")
            .Title("What is your class?")
            .PageSize(8));
    // var previouslyFoundPlayerUnitPtr = IntPtr.Zero;
    // if (AnsiConsole.Prompt(new ConfirmationPrompt("Do you have a previous int pointer offset for the player?")))
    // {
    //     previouslyFoundPlayerUnitPtr = IntPtr.Parse(AnsiConsole.Ask<string>("Enter the offset: "));
    // }

    var previouslyFoundHashTablePtr = IntPtr.Zero;
    if (AnsiConsole.Prompt(new ConfirmationPrompt("Do you have a previous int pointer offset for the hashTable?")))
    {
        previouslyFoundHashTablePtr = IntPtr.Parse(AnsiConsole.Ask<string>("Enter the offset: "));
    }

    AnsiConsole.Status()
        .Spinner(Spinner.Known.Star)
        .SpinnerStyle(Style.Parse("green bold"))
        .Start("Finding Unit HashTable Offset...", ctx =>
        {
            using (var processContext = new ProcessContext(Process.GetProcessById(pid1)))
            {
                GameManager.SetProcessContext(processContext);
                var buffer = processContext.ReadModuleMemory();
                var monsterTablePointer = IntPtr.Zero;
                var hashTablePointer = IntPtr.Zero;
                var charsiPointer = IntPtr.Zero;
                var shownId = 0;
                var bufferPosition = 0;
                var cancellationTokenSource = new CancellationTokenSource();
                var cancellationTokenSourceForCharsi = new CancellationTokenSource();

                //GetCharsiPtr();
                
                try
                {
                    var startingOffset = (previouslyFoundHashTablePtr == IntPtr.Zero
                    ? 0
                    : (int)((previouslyFoundHashTablePtr.ToInt64() - processContext.BaseAddr.ToInt64())));

                    Parallel.For(startingOffset, buffer.Length,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = 100, CancellationToken = cancellationTokenSource.Token
                        },
                        i =>
                        {
                            if (i > shownId)
                            {
                                shownId = i;
                                ctx.Status(
                                    $"Finding HashTable Offset... {i}/{buffer.Length} --> {Math.Floor((i / (double)buffer.Length * 100))}%");
                            }
                            
                            var currentPointer = IntPtr.Add(processContext.BaseAddr, i);
                            try
                            {
                                var playerHashTable = processContext.Read<MapAssist.Structs.UnitHashTable>(currentPointer);
                                if (playerHashTable.UnitTable[0] != IntPtr.Zero 
                                    && processContext.Read<MapAssist.Structs.UnitAny>(playerHashTable.UnitTable[0]) is UnitAny playerUnit 
                                    && playerUnit.UnitType == UnitType.Player 
                                    && playerUnit.pAct != IntPtr.Zero
                                    && playerUnit.pInventory != IntPtr.Zero
                                    && playerUnit.playerClass.ToString().Equals(@class,StringComparison.InvariantCultureIgnoreCase))
                                {
                                    // var monsterHashTable = processContext.Read<MapAssist.Structs.UnitHashTable>(currentPointer + 128 * 8 * (int)UnitType.Monster);
                                    // if (monsterHashTable.UnitTable[0] != IntPtr.Zero
                                    //     && processContext.Read<MapAssist.Structs.UnitAny>(playerHashTable.UnitTable[0])
                                    //         is UnitAny monsterUnit
                                    //     && monsterUnit.UnitType == UnitType.Monster
                                    //     && monsterUnit.Mode != 0
                                    //     && monsterUnit.Mode != 12
                                    //     && !NPC.Dummies.ContainsKey(monsterUnit.TxtFileNo))
                                    // {
                                    //     var objectHashTable = processContext.Read<MapAssist.Structs.UnitHashTable>(currentPointer + 128 * 8 * (int)UnitType.Object);
                                    //     if (objectHashTable.UnitTable[0] != IntPtr.Zero
                                    //         && processContext.Read<MapAssist.Structs.UnitAny>(
                                    //                 playerHashTable.UnitTable[0])
                                    //             is UnitAny objectUnit
                                    //         && objectUnit.UnitType == UnitType.Object)
                                    //     {
                                    var playerModel = new UnitPlayer(playerHashTable.UnitTable[0]);
                                    // if (playerModel.Name?.Equals("Manaorb", StringComparison.InvariantCultureIgnoreCase) ?? false)
                                    // {
                                        hashTablePointer = currentPointer;
                                        bufferPosition = i;
                                        cancellationTokenSource.Cancel();
                                    // }
                                    // }
                                    // }
                                }
                                
                                
                                
                                // var first = playerHashTable.UnitTable[0];
                                //
                                // if (first != IntPtr.Zero)
                                // {
                                //     var firstUnit = processContext.Read<MapAssist.Structs.UnitAny>(first);
                                //     if (firstUnit.UnitType == UnitType.Monster &&
                                //         playerHashTable.UnitTable.Any(ptr =>
                                //             new UnitMonster(ptr).Npc == Npc.Charsi))
                                //     {
                                //         AnsiConsole.MarkupLine(
                                //             $"Found offset: [bold yellow]{currentPointer.ToInt64() - processContext.BaseAddr.ToInt64():X}[/]");
                                //         monsterTablePointer = currentPointer;
                                //         bufferPosition = i;
                                //         cancellationTokenSource.Cancel();
                                //     }
                                // }
                            }
                            catch (Exception ex)
                            {
                                AnsiConsole.MarkupLine($"[bold red]Error[/] - {ex.Message}");
                            }
                            
                            
                        });

                }
                catch (OperationCanceledException ex)
                {
                    AnsiConsole.MarkupLine($"Found HashTable Pointer Offset: [bold yellow]{hashTablePointer}[/]");
                }

                // var playerPointer = IntPtr.Zero;
                // var hashTablePointer = IntPtr.Zero;
                // var cancellationTokenSourceForPlayer = new CancellationTokenSource();
                // var cancellationTokenSourceForHashTable = new CancellationTokenSource();

                // IntPtr GetCharsiPtr()
                // {
                //     try
                //     {
                //         var startingOffset = (previouslyFoundCharsiPtr == IntPtr.Zero
                //             ? 0
                //             : (int)((previouslyFoundCharsiPtr.ToInt64() - processContext.BaseAddr.ToInt64())));
                //         Parallel.For(startingOffset, buffer.Length,
                //             new ParallelOptions
                //             {
                //                 MaxDegreeOfParallelism = 100, CancellationToken = cancellationTokenSourceForCharsi.Token
                //             },
                //             i =>
                //             {
                //                 if (i > shownId)
                //                 {
                //                     shownId = i;
                //                     ctx.Status(
                //                         $"Finding Charsi Pointer Offset... {i}/{buffer.Length} --> {Math.Floor((i / (double)buffer.Length * 100))}%");
                //                 }
                //     
                //                 var currentPointer = IntPtr.Add(processContext.BaseAddr, i);
                //                 try
                //                 {
                //                     //Finding Charsi
                //                     var monsterPtr = processContext.Read<UnitAny>(currentPointer);
                //                     if (monsterPtr.UnitType == UnitType.Monster)
                //                     {
                //                         try
                //                         {
                //                             var monster = new UnitMonster(currentPointer);
                //                             if (monster.Npc == Npc.Charsi)
                //                             {
                //                                 charsiPointer = currentPointer;
                //                                 cancellationTokenSourceForCharsi.Cancel();
                //                             }
                //                         }catch (Exception ex)
                //                         {
                //                             AnsiConsole.MarkupLine($"[bold red]Error[/] - {ex.Message}");
                //                         }
                //                     }
                //                 }
                //                 catch (Exception ex)
                //                 {
                //                     AnsiConsole.MarkupLine($"[bold red]Error[/] - {ex.Message}");
                //                 }
                //             });
                //     }
                //     catch (OperationCanceledException ex)
                //     {
                //         AnsiConsole.MarkupLine($"Found Charsi Pointer Offset: [bold yellow]{charsiPointer}[/]");
                //     }
                //
                //     return charsiPointer;
                // }

                // Finding the HashTable
                // Start by finding the pointer address to the player
                // try
                // {
                //     var startingOffset = (previouslyFoundHashTablePtr == IntPtr.Zero
                //         ? 0
                //         : (int)((previouslyFoundHashTablePtr.ToInt64() - processContext.BaseAddr.ToInt64())));
                //     shownId = 0;
                //     Parallel.For(startingOffset, buffer.Length,
                //         new ParallelOptions
                //         {
                //             MaxDegreeOfParallelism = 100,
                //             CancellationToken = cancellationTokenSourceForHashTable.Token
                //         },
                //         i =>
                //         {
                //             if (i > shownId)
                //             {
                //                 shownId = i;
                //                 ctx.Status(
                //                     $"Finding Unit HashTable Offset... {i}/{buffer.Length} --> {Math.Floor((i / (double)buffer.Length * 100))}%");
                //             }
                //
                //             var currentPointer = IntPtr.Add(processContext.BaseAddr, i);
                //             try
                //             {
                //                 var hashTable = processContext.Read<MapAssist.Structs.UnitHashTable>(currentPointer);
                //                 
                //                 var first = hashTable.UnitTable[0];
                //
                //                 if (first != IntPtr.Zero)
                //                 {
                //                     var firstUnit = processContext.Read<MapAssist.Structs.UnitAny>(first);
                //                     if (firstUnit.UnitType == UnitType.Player && firstUnit.playerClass > 0 &&
                //                         hashTable.UnitTable.Any(ptr =>
                //                             processContext.Read<MapAssist.Structs.UnitAny>(ptr).playerClass.ToString()
                //                                 .Equals(@class, StringComparison.InvariantCultureIgnoreCase)))
                //                     {
                //                         AnsiConsole.MarkupLine(
                //                             $"Found offset: [bold yellow]{currentPointer.ToInt64() - processContext.BaseAddr.ToInt64():X}[/]");
                //                         hashTablePointer = currentPointer;
                //                         bufferPosition = i;
                //                         cancellationTokenSourceForHashTable.Cancel();
                //                     }
                //                 }
                //             }
                //             catch (Exception ex)
                //             {
                //                 AnsiConsole.MarkupLine($"[bold red]Error[/] - {ex.Message}");
                //             }
                //         });
                // }
                // catch (OperationCanceledException ex)
                // {
                //     AnsiConsole.MarkupLine($"Found Unit HashTable Offset: [bold yellow]{hashTablePointer}[/]");
                // }

                AnsiConsole.MarkupLine($"Found buffer position: [bold yellow]{bufferPosition}[/]");
                if (bufferPosition >= 300 && bufferPosition + 300 <= buffer.Length)
                {
                    AnsiConsole.MarkupLine($"Printing buffer area 300 before struct:");
                    var newBytes = new byte[300];
                    Buffer.BlockCopy(buffer, bufferPosition - 300, newBytes, 0, 300);
                    AnsiConsole.MarkupLine("Before:");
                    AnsiConsole.MarkupLine(BitConverter.ToString(newBytes));
                    Buffer.BlockCopy(buffer, bufferPosition, newBytes, 0, 300);
                    AnsiConsole.MarkupLine("After:");
                    AnsiConsole.MarkupLine(BitConverter.ToString(newBytes));
                }
            }
        });
}

void GetMenuData(int pid)
{
    AnsiConsole.Prompt(new ConfirmationPrompt("Do you have 1 - your map showing 2 - skill tree opened?"));
    
    var previousltFoundIntPtr = IntPtr.Zero;
    if (AnsiConsole.Prompt(new ConfirmationPrompt("Do you have a previous int pointer offset?")))
    {
        previousltFoundIntPtr = IntPtr.Parse(AnsiConsole.Ask<string>("Enter the offset: "));
    }

    AnsiConsole.Status()
        .Spinner(Spinner.Known.Star)
        .SpinnerStyle(Style.Parse("green bold"))
        .Start("Finding Menu Data Offset...", ctx =>
        {
            using (var processContext = new ProcessContext(Process.GetProcessById(pid)))
            {
                var buffer = processContext.ReadModuleMemory();
                var gameNamePointer = IntPtr.Zero;
                var cancellationTokenSource = new CancellationTokenSource();
                var shownId = 0;
                var bufferPosition = 0;
                // try
                // {
                    // "1110010010000xxxxxxxxx0000x00"
                    var pattern = new Pattern("10 00 10 00 1");
                    IntPtr[] patternAddresses = FindAllPatternMatches(processContext.BaseAddr, buffer, pattern);
                    // var offsetBuffer = new byte[4];
                    // var resultRelativeAddress = IntPtr.Add(patternAddress, 3);
                    
                    // AnsiConsole.MarkupLine($"Found Game Name Offset: [bold yellow]{patternAddress}[/]");
                    
                    
                    AnsiConsole.MarkupLine("Please close your skill tree tab");
                    Thread.Sleep(1000);
                    AnsiConsole.MarkupLine("    3");
                    Thread.Sleep(1000);
                    AnsiConsole.MarkupLine("    2");
                    Thread.Sleep(1000);
                    AnsiConsole.MarkupLine("    1");
                    Thread.Sleep(1000);
                    
                    var pattern2 = new Pattern("10 00 00 00 1");
                    buffer = processContext.ReadModuleMemory();
                    IntPtr[] patternAddresses2 = FindAllPatternMatches(processContext.BaseAddr, buffer, pattern2);

                    // AnsiConsole.MarkupLine($"Found Game Name Offset: [bold yellow]{patternAddress2}[/]");
                    var intersection = patternAddresses.ToList().Intersect(patternAddresses2.ToList());
                    if (intersection.Any())
                    {
                        AnsiConsole.MarkupLine("We found the same address, this is good!");
                        // List of intersections
                        AnsiConsole.MarkupLine($"Found Game Name Offset: [bold yellow]{intersection.First()}[/]");
                        if(intersection.Count() > 1)
                        {
                            AnsiConsole.MarkupLine("We found more than one address, this is bad!");
                        }
                    }
                    
                //     var startingOffset = (previousltFoundIntPtr == IntPtr.Zero
                //         ? 0
                //         : (int)((previousltFoundIntPtr.ToInt64() - processContext.BaseAddr.ToInt64())));
                //     Parallel.For(startingOffset, buffer.Length,
                //         new ParallelOptions
                //         {
                //             MaxDegreeOfParallelism = 100, CancellationToken = cancellationTokenSource.Token
                //         },
                //         i =>
                //         {
                //             if (i > shownId)
                //             {
                //                 shownId = i;
                //                 ctx.Status(
                //                     $"Finding Game Name Offset... {i}/{buffer.Length} --> {Math.Floor((i / (double)buffer.Length * 100))}%");
                //             }
                //
                //             var currentPointer = IntPtr.Add(processContext.BaseAddr, i);
                //             try
                //             {
                //                 var sess = processContext.Read<MapAssist.Structs.Session>(currentPointer);
                //                 if (Encoding.UTF8.GetString(sess.GameName)
                //                     .Equals(gameName, StringComparison.InvariantCultureIgnoreCase))
                //                 {
                //                     gameNamePointer = currentPointer;
                //                     bufferPosition = i;
                //                     cancellationTokenSource.Cancel();
                //                 }
                //             }
                //             catch (Exception ex)
                //             {
                //                 AnsiConsole.MarkupLine($"[bold red]Error[/] - {ex.Message}");
                //             }
                //         });
                // }
                // catch (OperationCanceledException ex)
                // {
                //     AnsiConsole.MarkupLine($"Found Game Name Offset: [bold yellow]{gameNamePointer}[/]");
                // }

                // AnsiConsole.MarkupLine($"Found buffer position: [bold yellow]{bufferPosition}[/]");
                // AnsiConsole.MarkupLine($"Printing buffer area 300 before and 300 into found struct:");
                // var newBytes = new byte[300];
                // Buffer.BlockCopy(buffer, bufferPosition - 300, newBytes, 0, 300);
                // AnsiConsole.MarkupLine("Before:");
                // AnsiConsole.MarkupLine(BitConverter.ToString(newBytes));
                // Buffer.BlockCopy(buffer, bufferPosition, newBytes, 0, 300);
                // AnsiConsole.MarkupLine("After:");
                // AnsiConsole.MarkupLine(BitConverter.ToString(newBytes));
            }
        });
    
    IntPtr FindPattern(IntPtr baseAddr, byte[] buffer, Pattern pattern)
    {
        for (var i = 0; i < buffer.Length; i++)
        {
            if (pattern.Match(buffer, i))
            {
                return IntPtr.Add(baseAddr, i);
            }
        }
        return IntPtr.Zero;
    }
    
    IntPtr[] FindAllPatternMatches(IntPtr baseAddr, byte[] buffer, Pattern pattern)
    {
        List<IntPtr> matches = new();
        for (var i = 0; i < buffer.Length; i++)
        {
            if (pattern.Match(buffer, i))
            {
                matches.Add(IntPtr.Add(baseAddr, i));
            }
        }
        return matches.ToArray();
    }
}

