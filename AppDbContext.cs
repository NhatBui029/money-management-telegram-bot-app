using Microsoft.EntityFrameworkCore;
using MoneyManagementBotApp.Entities;

namespace MoneyManagementBotApp;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Transaction> Transactions { get; set; }
    public DbSet<Category> Categories { get; set; }
    public DbSet<AllowedUser> AllowedUsers { get; set; }
}