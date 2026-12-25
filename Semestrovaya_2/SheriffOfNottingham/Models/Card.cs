namespace SheriffOfNottingham.Models;

public class Card
{
    public string Name { get; set; }

    public int Value { get; set; }

    public int Penalty { get; set; }

    public bool IsContraband { get; set; }

    public Card(string name, int value, int penalty, bool isContraband)
    {
        Name = name;
        Value = value;
        Penalty = penalty;
        IsContraband = isContraband;
    }
}