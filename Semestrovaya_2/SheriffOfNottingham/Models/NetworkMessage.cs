namespace SheriffOfNottingham.Models;

public class NetworkMessage<T>
{
    public string Type { get; set; } = "";

    public T? Data { get; set; }
}