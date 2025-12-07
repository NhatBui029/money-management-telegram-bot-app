namespace MoneyManagementBotApp.Entities;

public class AllowedUser
{
    public int Id { get; set; }
    public long TelegramUserId { get; set; }
    public bool IsAdmin { get; set; } = false;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}
