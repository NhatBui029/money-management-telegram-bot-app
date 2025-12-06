using Microsoft.EntityFrameworkCore;
using MoneyManagementBotApp.Entities;

namespace MoneyManagementBotApp; // <--- QUAN TRỌNG: Phải có namespace này

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Transaction> Transactions { get; set; }
    public DbSet<Category> Categories { get; set; }
}