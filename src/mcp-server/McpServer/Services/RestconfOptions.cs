namespace McpServer.Services;

public class RestconfOptions
{
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "123";
    public int TimeoutSeconds { get; set; } = 30;
}