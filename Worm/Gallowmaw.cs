using Meitou.Data.Fcs;
using static Meitou.Data.Fcs.FcsRecordType;

bool landing = args.Length > 0;
bool stego = args.Length == 2 && args[1] == "--stegodigrade";
string name = stego ? "Stegodigrade" : "Gallowmaw";
string jaws = stego ? "stegodigrade.snout" : "gallowmaw.mandibles";
string assets = @".\mods\" + name + @"\" + name;
var mod = new FcsFile
{
    Author = name,
    Description = landing ? name + "s roam the Mars landing site." : "Solitary Gallowmaws hunt in the Great Desert.",
    Merge = new FcsMergeInfo(1, 0, []),
    DeleteRequests = [],
    NextId = 10,
};

var race = Add(1, Race, name);
race.Bools["single gender"] = true;
race.Bools["cant enter buildings"] = true;
race.Bools["carriable"] = false;
race.Bools["self healing"] = true;
race.Bools["playable"] = false;
race.Ints["heal stat"] = 9;
race.Ints["blood colour"] = 0x36C536;
race.Ints["speed min skill"] = 23;
race.Ints["speed max skill"] = 39;
race.Floats["walk speed"] = stego ? 6.8f : 10;
race.Floats["pathfind acceleration"] = 12;
race.Floats["pathfind footprint radius"] = stego ? 30 : 27;
race.Floats["hull size X"] = stego ? 28 : 22;
race.Floats["hull size Y"] = stego ? 42 : 23;
race.Floats["hull size Z"] = stego ? 70 : 72;
race.Floats["min blood"] = 90;
race.Floats["max blood"] = 280;
race.Floats["hunger rate"] = 1.3f;
race.Floats["heal rate"] = 1;
race.Floats["bleed rate"] = 0.8f;
race.Floats["water avoidance"] = 2;
race.Floats["portrait distance"] = 32;
race.Floats["portrait offset z"] = 26;
foreach (string sex in new[] { "male", "female" })
{
    race.Filenames[sex + " mesh"] = assets + ".mesh";
    race.Filenames["body texture " + sex] = assets + "_color.png";
    race.Filenames["nm " + sex] = assets + "_normal.png";
}
race.References["combat anatomy"] =
[
    new("32-gamedata.quack", 160, 270, 0),
    new("101-gamedata.quack", 290, 420, 0),
    new("100-gamedata.quack", 310, 350, 0),
    new("4019-gamedata.base", 60, 185, 0),
    new("4018-gamedata.base", 60, 185, 0),
    new("30-gamedata.quack", 60, 220, 0),
    new("31-gamedata.quack", 60, 220, 0),
];
race.References["AI Goals"] = [new("43867-gamedata.base", 4, 100, 0), new("64595-rebirth.mod", 4, 100, 0)];

var weapon = Add(2, Weapon, stego ? "Stegodigrade snout" : "Gallowmaw mandibles");
weapon.Strings["meitou class"] = jaws;
weapon.Ints["skill category"] = 13;
weapon.Ints["skill category animation override"] = 21;
weapon.Ints["length"] = 13;
weapon.Bools["can block"] = false;
weapon.Floats["cut damage multiplier"] = 1.1f;
weapon.Floats["blunt damage multiplier"] = 0.85f;
weapon.Floats["bleed mult"] = 1.15f;
weapon.Floats["armour penetration"] = 0.1f;

var bite = Add(3, CombatTechnique, name + " plunging bite");
bite.Strings["meitou class"] = jaws;
bite.Strings["anim name"] = "attack1";
bite.Ints["animal"] = 13;
bite.Ints["attack direction 1"] = 1;
bite.Ints["num techniques"] = 1;
bite.Ints["limb 1"] = 4;
bite.Ints["power 1"] = 100;
bite.Ints["max simultaneous hits"] = 1;
bite.Floats["anim blocked frame 1"] = 24f / 36;
bite.Floats["anim stop frame 1"] = 1;
bite.Floats["anim hesitate point"] = 0.42f;
bite.Floats["anim speed mult"] = 1;
bite.Floats["num frames"] = 1;
bite.Floats["chance"] = 1;
bite.Floats["max skill"] = 999;
bite.Floats["min skill"] = -100;
bite.Floats["max encumbrance"] = 999;
bite.Floats["acceptable end time"] = 0.95f;

// Clip seconds per world unit at adult size. Both exports use scale 60. Stegodigrade strides come from rig.py step().
var walk = stego
    ? Gait(4, "walk", -99, 6.8f, 15, 1.2f / (0.136f * 60))
    : Gait(4, "walk", -99, 10, 22, 1.2f / (0.201441f * 60));
var run = stego
    ? Gait(5, "run", 8, 16.56f, 2000, (20f / 30) / (0.184f * 60))
    : Gait(5, "run", 12, 28, 2000, 1f / 28);
var animal = Add(6, AnimalCharacter, name);
animal.Ints["animal strength"] = 36;
animal.Ints["attack type"] = 13;
animal.Ints["combat stats"] = 38;
animal.Ints["stats randomise"] = 6;
animal.Ints["inventory w"] = 6;
animal.Ints["inventory h"] = 8;
animal.Floats["scale min"] = 0.4f;
animal.Floats["scale max"] = 1;
animal.Floats["lifespan"] = 32;
animal.Floats["HP mult"] = 1;
animal.Floats["turn rate"] = 32;
animal.References["race"] = [new(race.StringId, 100, 0, 0)];
animal.References["weapon"] = [new(weapon.StringId, 0, 0, 0)];
animal.References["weapon level"] = [new("912-gamedata.base", 0, 0, 0)];
animal.References["animations"] =
[
    new("2861-gamedata.base", 0, 0, 0),
    new(walk.StringId, 0, 0, 0),
    new(run.StringId, 0, 0, 0),
    new("4024-gamedata.base", 0, 0, 0),
    new("4023-gamedata.base", 0, 0, 0),
];
animal.References["death items"] = [new("42243-rebirth.mod", 5, 0, 0), new("50567-rebirth.mod", 9, 0, 0)];

var faction = Add(7, Faction, name + "s");
faction.Bools["not real"] = true;
faction.Ints["default relation"] = 0;
faction.Ints["enemy classification"] = -10;

var patrol = Add(8, SquadTemplate, "Solitary " + name);
patrol.References["animals"] = [new(animal.StringId, 1, 1, 90)];
patrol.References["AI packages"] = [new("42157-rebirth.mod", 0, 0, 0)];
patrol.References["faction"] = [new(faction.StringId, 0, 0, 0)];
patrol.Bools["dont multiply"] = true;
patrol.Floats["animal age random"] = 0.2f;
patrol.Ints["force speed"] = 3;

if (!landing)
{
    var desert = Add(0, BiomeGroup, "The Great Desert");
    desert.StringId = "55621-rebirth.mod";
    desert.References["homeless spawns"] = [new(patrol.StringId, 4, 0, 0)];
}

FcsWriter.WriteFile(mod, landing ? args[0] : "mods/Gallowmaw/Gallowmaw.mod");

/// <summary>
/// Record identifiers stay fixed across balance changes and save reloads.
/// </summary>
FcsRecord Add(int id, FcsRecordType type, string title)
{
    var record = new FcsRecord { RecordType = type, Name = title, StringId = id + "-" + name + ".mod", Flags = id == 0 ? 17u : 16u, ByteSize = 1 };
    mod.Records.Add(record);
    return record;
}

/// <summary>
/// Set the speed interval over which the animal animation blends with the other gait.
/// </summary>
FcsRecord Gait(int id, string clip, float min, float ideal, float max, float rate)
{
    var gait = Add(id, AnimalAnimation, name + " " + clip);
    gait.Strings["anim name"] = clip;
    gait.Strings["layer"] = "lower";
    gait.Ints["chance"] = 100;
    gait.Ints["is combat mode"] = 2;
    gait.Ints["stealth mode"] = 2;
    gait.Bools["loop"] = true;
    gait.Bools["normalise"] = true;
    gait.Floats["move speed"] = ideal;
    gait.Floats["min speed"] = min;
    gait.Floats["max speed"] = max;
    gait.Floats["play speed"] = rate;
    return gait;
}
