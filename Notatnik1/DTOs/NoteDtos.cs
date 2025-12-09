namespace DTOs;

// Input payload for POST/PUT
public class NoteCreateUpdateDto
{
    public string content { get; set; } = default!;
}

// Output payload for responses and lists
public class NoteResponseDto
{
    public int id { get; set; }
    public string content { get; set; } = default!;
}
