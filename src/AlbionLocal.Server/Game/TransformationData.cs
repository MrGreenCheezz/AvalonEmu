using AlbionLocal.Server.Data;

namespace AlbionLocal.Server.Game;

/// <summary>
/// Transformation definitions from the client's transformations.bin. The client assigns their ids from the same
/// counter used by the character definitions loaded first, so the first transformation id is the number of
/// characters.bin's Character elements, not zero.
/// </summary>
public sealed class TransformationData
{
    private readonly Dictionary<string, int> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string?[]> _spells = [];
    private readonly string?[] _names;
    private readonly int _firstId;

    private TransformationData(string?[] names, int firstId)
    {
        _names = names;
        _firstId = firstId;
        for (var id = 0; id < names.Length; id++)
            if (names[id] is { Length: > 0 } name)
                _byName.TryAdd(name, firstId + id);
    }

    public int Count => _names.Length;

    public int? IdOf(string? name) =>
        name is not null && _byName.TryGetValue(name, out var id) ? id : null;

    public string? NameOf(int id) => id >= _firstId && id < _firstId + _names.Length ? _names[id - _firstId] : null;

    /// <summary>The spell in a transformation CharacterSpellSlot 15-20, by its name in transformations.bin.</summary>
    public string? SpellNameOf(int id, int slot)
    {
        if (slot is < 15 or > 20 || !_spells.TryGetValue(id, out var spells)) return null;
        return spells[slot - 15];
    }

    public static TransformationData Load(GameDataFile file, GameDataFile characters)
    {
        var names = new List<string?>();
        var definitions = new List<string?[]>();
        foreach (var element in file.Elements())
        {
            names.Add((string?)element.Attribute("uniquename"));
            var spells = new string?[6];
            if (element.Name.LocalName == "transformation")
                foreach (var spell in element.Descendants("spell"))
                {
                    var slot = (string?)spell.Attribute("slot") switch
                    {
                        "mainhand1" => 0,
                        "mainhand2" => 1,
                        "offhandormainhand3" => 2,
                        "armor" => 3,
                        "head" => 4,
                        "shoes" => 5,
                        _ => -1,
                    };
                    if (slot >= 0) spells[slot] = (string?)spell.Attribute("uniquename");
                }
            definitions.Add(spells);
        }

        // characters.bin's two Character definitions occupy the first ids in the same client-side counter.
        var firstId = characters.Elements()
            .SelectMany(root => root.DescendantsAndSelf())
            .Count(element => element.Name.LocalName == "Character");
        var data = new TransformationData([.. names], firstId);
        for (var i = 0; i < definitions.Count; i++) data._spells[firstId + i] = definitions[i];
        return data;
    }
}
