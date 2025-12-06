namespace MoneyManagementBotApp.Entities;

using System;

public class Transaction
{
    public int Id { get; set; }
    public long TelegramUserId { get; set; } // ID người chat
    
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!; // Navigation property

    public decimal Amount { get; set; }      // Số tiền
    public string? Note { get; set; }        // Ghi chú
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
