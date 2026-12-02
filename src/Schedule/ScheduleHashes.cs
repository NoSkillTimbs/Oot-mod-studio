using System.Text;

namespace OotModStudio.Schedule;

/// The schedule files store enum values as MurmurHash3 (x86, 32-bit, seed 0) of the value's name. These names were
/// recovered by hashing candidates against every value in Component/AIScheduleParam (ActionN, WanderN, SleepN,
/// GoBackHome; Always/Free/Noon/Night; emotions, postures, …). Unknown values show as their number.
public static class ScheduleHashes
{
    public static uint Murmur3(string s, uint seed = 0)
    {
        var key = Encoding.UTF8.GetBytes(s);
        const uint c1 = 0xcc9e2d51, c2 = 0x1b873593;
        uint h = seed;
        int n = key.Length, blocks = n / 4;
        for (int i = 0; i < blocks; i++)
        {
            uint k = BitConverter.ToUInt32(key, i * 4);
            k *= c1; k = (k << 15) | (k >> 17); k *= c2;
            h ^= k; h = (h << 13) | (h >> 19); h = h * 5 + 0xe6546b64;
        }
        uint t = 0;
        int tail = blocks * 4;
        switch (n & 3)
        {
            case 3: t ^= (uint)key[tail + 2] << 16; goto case 2;
            case 2: t ^= (uint)key[tail + 1] << 8; goto case 1;
            case 1: t ^= key[tail]; t *= c1; t = (t << 15) | (t >> 17); t *= c2; h ^= t; break;
        }
        h ^= (uint)n;
        h ^= h >> 16; h *= 0x85ebca6b; h ^= h >> 13; h *= 0xc2b2ae35; h ^= h >> 16;
        return h;
    }

    static readonly Dictionary<uint, string> Names = Build();

    static Dictionary<uint, string> Build()
    {
        var names = new List<string>
        {
            // ActionTimeDivision
            "Always", "Free", "Noon", "Night",
            // ActionType
            "GoBackHome",
            // Emotion, posture, equipment, turn, response (Setting.*)
            "Normal", "Thinking", "Surprise", "Sorrow", "Pleasure", "Sit", "Stand", "Hold", "Equip", "Invisible",
            "None", "TurnTo", "Turn", "TurnFront", "OnlyFace",
        };
        for (int i = 0; i <= 30; i++) { names.Add($"Action{i}"); names.Add($"Wander{i}"); names.Add($"Sleep{i}"); }
        var d = new Dictionary<uint, string>();
        foreach (var n in names) d.TryAdd(Murmur3(n), n);
        return d;
    }

    public static string Name(uint hash) => Names.TryGetValue(hash, out var n) ? n : hash.ToString();

    public static readonly uint Always = Murmur3("Always"), Free = Murmur3("Free"), Noon = Murmur3("Noon"), Night = Murmur3("Night");
    /// An entry without ActionType is Action1 (the field's default; designers' comments match the explicit Action1 entries).
    public static readonly uint DefaultAction = Murmur3("Action1");
}
