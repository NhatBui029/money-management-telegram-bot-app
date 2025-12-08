namespace MoneyManagementBotApp.Entities;

using System;

public class Transaction
{
    public int Id { get; set; }
    public long TelegramUserId { get; set; }  
    
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!; 

    public decimal Amount { get; set; }      
    public string? Note { get; set; }        
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
