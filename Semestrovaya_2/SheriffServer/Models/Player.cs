namespace SheriffServer.Models;

public class Player
{
    public string Nickname { get; set; }
    // Список Players виден всей комнате. Личные данные и карты в него не включаем.
    [System.Text.Json.Serialization.JsonIgnore]
    public string Email { get; set; }
    
    [System.Text.Json.Serialization.JsonIgnore]
    public List<Card?> Hand { get; set; } = new();
    
    public bool IsSheriff { get; set; }
    
    public bool HasMarketed { get; set; }
    
    public bool HasSubmittedBag { get; set; }
    
    public bool HasBeenInspected { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Bag Bag { get; set; } = new();
    
    public int Coins { get; set; } = 50;
    
    [System.Text.Json.Serialization.JsonIgnore]
    public List<Card> Stall { get; set; } = new();

    public Player(string nickname, string email)
    {
        Nickname = nickname;
        Email = email;
    }
}