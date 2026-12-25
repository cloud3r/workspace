namespace SheriffServer.Models;

public class Player
{
    public string Nickname { get; set; }
    public string Email { get; set; }
    
    public List<Card?> Hand { get; set; } = new();
    
    public bool IsSheriff { get; set; }
    
    public bool HasMarketed { get; set; }
    
    public bool HasSubmittedBag { get; set; }
    
    public bool HasBeenInspected { get; set; }
    public Bag Bag { get; set; } = new();
    
    public int Coins { get; set; } = 50;
    
    public List<Card> Stall { get; set; } = new();

    public Player(string nickname, string email)
    {
        Nickname = nickname;
        Email = email;
    }
}