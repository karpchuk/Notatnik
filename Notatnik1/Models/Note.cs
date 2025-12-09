namespace Models;

public class Note
{
    public int Id { get; set; }
    public string Content { get; set; } = default!;
    public int UserId { get; set; }
    public User User { get; set; } = default!;
}
