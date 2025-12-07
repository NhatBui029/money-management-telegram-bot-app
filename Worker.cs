using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Microsoft.EntityFrameworkCore;
using MoneyManagementBotApp.Entities;

namespace MoneyManagementBotApp;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly string _botToken;

    public Worker(ILogger<Worker> logger, IConfiguration configuration, IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _botToken = configuration["BotConfiguration:BotToken"] ?? throw new ArgumentNullException("BotToken chưa được cấu hình!");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var botClient = new TelegramBotClient(_botToken);

        var receiverOptions = new ReceiverOptions
        {
            AllowedUpdates = Array.Empty<UpdateType>()
        };

        botClient.StartReceiving(
            updateHandler: HandleUpdateAsync,
            pollingErrorHandler: HandlePollingErrorAsync,
            receiverOptions: receiverOptions,
            cancellationToken: stoppingToken
        );

        // Set commands for all users (regular commands)
        await botClient.SetMyCommandsAsync(new[]
        {
            new BotCommand { Command = "expense", Description = "Thêm chi tiêu mới" },
            new BotCommand { Command = "add_category", Description = "Tạo danh mục mới" },
            new BotCommand { Command = "report", Description = "Xem báo cáo chi tiêu" }
        }, scope: new BotCommandScopeDefault(), cancellationToken: stoppingToken);

        // Set commands for admins only
        using (var scope = _serviceProvider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admins = await db.AllowedUsers.Where(u => u.IsAdmin).ToListAsync(stoppingToken);
            
            foreach (var admin in admins)
            {
                await botClient.SetMyCommandsAsync(new[]
                {
                    new BotCommand { Command = "expense", Description = "Thêm chi tiêu mới" },
                    new BotCommand { Command = "add_category", Description = "Tạo danh mục mới" },
                    new BotCommand { Command = "report", Description = "Xem báo cáo chi tiêu" },
                    new BotCommand { Command = "allow_user", Description = "[Admin] Cho phép user sử dụng bot" },
                    new BotCommand { Command = "revoke_user", Description = "[Admin] Thu hồi quyền user" },
                    new BotCommand { Command = "list_user", Description = "[Admin] Xem danh sách users" }
                }, scope: new BotCommandScopeChat { ChatId = admin.TelegramUserId }, cancellationToken: stoppingToken);
            }
        }

        _logger.LogInformation("Bot đã khởi động và đang lắng nghe...");
        await Task.Delay(-1, stoppingToken);
    }

    private async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
    {
        // 1. XỬ LÝ KHI BẤM NÚT (CallbackQuery)
        if (update.Type == UpdateType.CallbackQuery)
        {
            var callback = update.CallbackQuery;
            if (callback == null)
            {
                return;
            }
            var userId = callback.From.Id;
            
            // Check if user is allowed
            if (!await IsUserAllowedAsync(userId, cancellationToken))
            {
                await botClient.AnswerCallbackQueryAsync(callback.Id, "❌ Bạn không có quyền sử dụng bot này.", showAlert: true, cancellationToken: cancellationToken);
                return;
            }
            
            var data = callback.Data;

            if (data != null && data.StartsWith("CAT_"))
            {
                var categoryId = data.Split('_')[1];
                
                // Gửi câu hỏi Force Reply kèm ID danh mục
                await botClient.SendTextMessageAsync(
                    chatId: callback.Message.Chat.Id,
                    text: $"Nhập [Số tiền] [Note] cho danh mục #{categoryId}\nVí dụ: 50000 an sang",
                    replyMarkup: new ForceReplyMarkup { InputFieldPlaceholder = "50000 an sang" },
                    cancellationToken: cancellationToken
                );
            }
            
            await botClient.AnswerCallbackQueryAsync(callback.Id, cancellationToken: cancellationToken);
            return;
        }

        // 2. XỬ LÝ TIN NHẮN TEXT (Message)
        if (update.Message is { } message && message.Text is { } messageText)
        {
            if (message.From == null)
            {
                return;
            }
            
            var userId = message.From.Id;
            
            // Check if user is allowed (skip check for unauthorized message)
            bool isAllowed = await IsUserAllowedAsync(userId, cancellationToken);
            bool isAdmin = await IsUserAdminAsync(userId, cancellationToken);
            
            // If not allowed and not an admin command, show error
            if (!isAllowed && !messageText.StartsWith("/allow_user") && !messageText.StartsWith("/revoke_user") && !messageText.StartsWith("/list_user"))
            {
                await botClient.SendTextMessageAsync(message.Chat.Id, 
                    $"❌ Bạn chưa được cấp quyền sử dụng bot này.\n\n👤 Your Telegram ID: `{userId}`\n\nVui lòng liên hệ admin để được cấp quyền.",
                    parseMode: ParseMode.Markdown,
                    cancellationToken: cancellationToken);
                return;
            }
            
            // A. XỬ LÝ TRẢ LỜI (FORCE REPLY)
            if (message.ReplyToMessage?.From?.IsBot == true)
            {
                var question = message.ReplyToMessage.Text;

                // CASE 1: Thêm Category mới
                if (question != null && question.StartsWith("Nhập tên danh mục mới:"))
                {
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        
                        // Check trùng theo user
                        bool exists = await db.Categories.AnyAsync(c => c.TelegramUserId == userId && c.Name == messageText, cancellationToken);
                        if (!exists)
                        {
                            db.Categories.Add(new Category { TelegramUserId = userId, Name = messageText });
                            await db.SaveChangesAsync(cancellationToken);
                            await botClient.SendTextMessageAsync(message.Chat.Id, $"✅ Đã tạo danh mục: {messageText}", cancellationToken: cancellationToken);
                        }
                        else
                        {
                            await botClient.SendTextMessageAsync(message.Chat.Id, $"⚠️ Danh mục '{messageText}' đã tồn tại.", cancellationToken: cancellationToken);
                        }
                    }
                    return;
                }

                // CASE 2: Thêm Transaction (Tiền + Note)
                if (question != null && question.StartsWith("Nhập [Số tiền]")) 
                {
                    var parts = question.Split('#');
                    if (parts.Length >= 2)
                    {
                        var idString = parts[1].Split(new[] { '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();

                        if (int.TryParse(idString, out int categoryId))
                        {
                            var inputParts = messageText.Trim().Split(' ', 2);
                            var amountString = inputParts[0];
                            var note = inputParts.Length > 1 ? inputParts[1] : null;

                            if (decimal.TryParse(amountString, out decimal amount))
                            {
                                using (var scope = _serviceProvider.CreateScope())
                                {
                                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                                    // Verify category belongs to user
                                    var category = await db.Categories
                                        .FirstOrDefaultAsync(c => c.Id == categoryId && c.TelegramUserId == userId, cancellationToken);
                                    
                                    if (category != null)
                                    {
                                        db.Transactions.Add(new Transaction
                                        {
                                            TelegramUserId = userId,
                                            CategoryId = categoryId,
                                            Amount = amount,
                                            Note = note,
                                            CreatedAt = DateTime.UtcNow
                                        });
                                        await db.SaveChangesAsync(cancellationToken);
                                        
                                        await botClient.SendTextMessageAsync(message.Chat.Id, 
                                            $"✅ Đã chi: {amount:N0}đ\n📁 Mục: {category.Name}\n📝 Note: {note ?? "Không có"}",
                                            cancellationToken: cancellationToken);
                                    }
                                    else
                                    {
                                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Danh mục không tồn tại hoặc không thuộc về bạn.", cancellationToken: cancellationToken);
                                    }
                                }
                            }
                            else
                            {
                                await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Số tiền không hợp lệ. Vui lòng nhập số (VD: 50000).", cancellationToken: cancellationToken);
                            }
                        }
                    }
                    return;
                }
                
                // CASE 3: Allow User
                if (question != null && question.StartsWith("Nhập Telegram User ID để cấp quyền:"))
                {
                    if (!long.TryParse(messageText.Trim(), out long targetUserId))
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ ID không hợp lệ. Vui lòng nhập số.", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        
                        // Check if user already exists in database
                        var existingUser = await db.AllowedUsers.FirstOrDefaultAsync(u => u.TelegramUserId == targetUserId, cancellationToken);
                        
                        if (existingUser != null)
                        {
                            await botClient.SendTextMessageAsync(message.Chat.Id, $"⚠️ User {targetUserId} đã có quyền sử dụng.", cancellationToken: cancellationToken);
                            return;
                        }
                        
                        // Check if user exists on Telegram
                        string? displayName = null;
                        try
                        {
                            var chat = await botClient.GetChatAsync(targetUserId, cancellationToken);
                            
                            if (!string.IsNullOrEmpty(chat.FirstName))
                            {
                                displayName = chat.FirstName;
                                if (!string.IsNullOrEmpty(chat.LastName))
                                {
                                    displayName += $" {chat.LastName}";
                                }
                            }
                            else if (!string.IsNullOrEmpty(chat.Username))
                            {
                                displayName = $"@{chat.Username}";
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Không thể lấy thông tin user {UserId} từ Telegram", targetUserId);
                            await botClient.SendTextMessageAsync(message.Chat.Id, 
                                $"❌ Không tìm thấy user với ID: {targetUserId}\n\nVui lòng kiểm tra lại ID hoặc đảm bảo user đã chat với bot ít nhất 1 lần.", 
                                cancellationToken: cancellationToken);
                            return;
                        }
                        
                        // Add user to database
                        db.AllowedUsers.Add(new AllowedUser
                        {
                            TelegramUserId = targetUserId,
                            IsAdmin = false,
                            AddedAt = DateTime.UtcNow
                        });
                        await db.SaveChangesAsync(cancellationToken);
                        
                        var successMessage = displayName != null 
                            ? $"✅ Đã cấp quyền cho user: {displayName} (ID: {targetUserId})"
                            : $"✅ Đã cấp quyền cho user: {targetUserId}";
                            
                        await botClient.SendTextMessageAsync(message.Chat.Id, successMessage, cancellationToken: cancellationToken);
                    }
                    return;
                }
                
                // CASE 4: Revoke User
                if (question != null && question.StartsWith("Nhập Telegram User ID để thu hồi quyền:"))
                {
                    if (!long.TryParse(messageText.Trim(), out long targetUserId))
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ ID không hợp lệ. Vui lòng nhập số.", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        var user = await db.AllowedUsers.FirstOrDefaultAsync(u => u.TelegramUserId == targetUserId, cancellationToken);
                        
                        if (user == null)
                        {
                            await botClient.SendTextMessageAsync(message.Chat.Id, $"⚠️ User {targetUserId} không tồn tại trong danh sách được cấp quyền.", cancellationToken: cancellationToken);
                            return;
                        }
                        
                        if (user.IsAdmin)
                        {
                            await botClient.SendTextMessageAsync(message.Chat.Id, $"⚠️ Không thể thu hồi quyền của admin. Hãy sửa trong database trước.", cancellationToken: cancellationToken);
                            return;
                        }
                        
                        // Get user display name before removing
                        string displayName = $"User {targetUserId}";
                        try
                        {
                            var chat = await botClient.GetChatAsync(targetUserId, cancellationToken);
                            if (!string.IsNullOrEmpty(chat.FirstName))
                            {
                                displayName = chat.FirstName;
                                if (!string.IsNullOrEmpty(chat.LastName))
                                {
                                    displayName += $" {chat.LastName}";
                                }
                            }
                            else if (!string.IsNullOrEmpty(chat.Username))
                            {
                                displayName = $"@{chat.Username}";
                            }
                        }
                        catch
                        {
                            // If can't get name, use ID
                        }
                        
                        db.AllowedUsers.Remove(user);
                        await db.SaveChangesAsync(cancellationToken);
                        await botClient.SendTextMessageAsync(message.Chat.Id, $"✅ Đã thu hồi quyền của: {displayName} (ID: {targetUserId})", cancellationToken: cancellationToken);
                    }
                    return;
                }
                
                // CASE 5: Report Start Date
                if (question != null && question.StartsWith("Nhập ngày bắt đầu"))
                {
                    if (!DateTime.TryParseExact(messageText.Trim(), "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out DateTime startDate))
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Định dạng ngày không hợp lệ. Vui lòng nhập theo định dạng dd/MM/yyyy (VD: 01/01/2024)", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    // Store start date in temporary storage (you might want to use a better solution like Redis or in-memory cache)
                    // For now, we'll ask for end date immediately
                    await botClient.SendTextMessageAsync(
                        chatId: message.Chat.Id,
                        text: $"Ngày bắt đầu: {startDate:dd/MM/yyyy}\n\nNhập ngày kết thúc (dd/MM/yyyy):",
                        replyMarkup: new ForceReplyMarkup { InputFieldPlaceholder = $"VD: {DateTime.Now:dd/MM/yyyy}" },
                        cancellationToken: cancellationToken
                    );
                    return;
                }
                
                // CASE 6: Report End Date
                if (question != null && question.StartsWith("Ngày bắt đầu:"))
                {
                    // Extract start date from question
                    var lines = question.Split('\n');
                    var startDateStr = lines[0].Replace("Ngày bắt đầu: ", "").Trim();
                    
                    if (!DateTime.TryParseExact(startDateStr, "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out DateTime startDate))
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Lỗi hệ thống. Vui lòng thử lại từ đầu với /report", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    if (!DateTime.TryParseExact(messageText.Trim(), "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out DateTime endDate))
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Định dạng ngày không hợp lệ. Vui lòng nhập theo định dạng dd/MM/yyyy (VD: 31/01/2024)", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    if (endDate < startDate)
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Ngày kết thúc phải sau ngày bắt đầu.", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    // Generate report
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        
                        var transactions = await db.Transactions
                            .Include(t => t.Category)
                            .Where(t => t.TelegramUserId == userId 
                                && t.CreatedAt >= startDate 
                                && t.CreatedAt <= endDate.AddDays(1).AddSeconds(-1))
                            .ToListAsync(cancellationToken);
                        
                        if (!transactions.Any())
                        {
                            await botClient.SendTextMessageAsync(message.Chat.Id, 
                                $"📊 *Báo cáo chi tiêu*\n\n" +
                                $"📅 Từ: {startDate:dd/MM/yyyy}\n" +
                                $"📅 Đến: {endDate:dd/MM/yyyy}\n\n" +
                                $"Không có giao dịch nào trong khoảng thời gian này.",
                                parseMode: ParseMode.Markdown,
                                cancellationToken: cancellationToken);
                            return;
                        }
                        
                        var categoryStats = transactions
                            .GroupBy(t => new { t.CategoryId, CategoryName = t.Category.Name })
                            .Select(g => new
                            {
                                CategoryName = g.Key.CategoryName,
                                TotalAmount = g.Sum(t => t.Amount),
                                Count = g.Count()
                            })
                            .OrderByDescending(x => x.TotalAmount)
                            .ToList();
                        
                        var totalAmount = transactions.Sum(t => t.Amount);
                        
                        var reportText = $"📊 *Báo cáo chi tiêu*\n\n" +
                                        $"📅 Từ: {startDate:dd/MM/yyyy}\n" +
                                        $"📅 Đến: {endDate:dd/MM/yyyy}\n" +
                                        $"━━━━━━━━━━━━━━━━━━━━\n\n";
                        
                        foreach (var stat in categoryStats)
                        {
                            var percentage = (stat.TotalAmount / totalAmount) * 100;
                            reportText += $"📁 *{stat.CategoryName}*\n" +
                                         $"   💰 {stat.TotalAmount:N0}đ ({percentage:F1}%)\n" +
                                         $"   📝 {stat.Count} giao dịch\n\n";
                        }
                        
                        reportText += $"━━━━━━━━━━━━━━━━━━━━\n" +
                                     $"💵 *Tổng chi tiêu:* {totalAmount:N0}đ\n" +
                                     $"📊 *Số giao dịch:* {transactions.Count}";
                        
                        await botClient.SendTextMessageAsync(message.Chat.Id, 
                            reportText,
                            parseMode: ParseMode.Markdown,
                            cancellationToken: cancellationToken);
                    }
                    return;
                }
            }

            // B. XỬ LÝ CÁC CÂU LỆNH (COMMANDS)
            
            // Lệnh: /allow_user
            if (messageText == "/allow_user")
            {
                if (!isAdmin)
                {
                    await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Chỉ admin mới có quyền thực hiện lệnh này.", cancellationToken: cancellationToken);
                    return;
                }
                
                await botClient.SendTextMessageAsync(
                    chatId: message.Chat.Id,
                    text: "Nhập Telegram User ID để cấp quyền:",
                    replyMarkup: new ForceReplyMarkup { InputFieldPlaceholder = "VD: 123456789" },
                    cancellationToken: cancellationToken
                );
                return;
            }
            
            // Lệnh: /revoke_user
            if (messageText == "/revoke_user")
            {
                if (!isAdmin)
                {
                    await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Chỉ admin mới có quyền thực hiện lệnh này.", cancellationToken: cancellationToken);
                    return;
                }
                
                await botClient.SendTextMessageAsync(
                    chatId: message.Chat.Id,
                    text: "Nhập Telegram User ID để thu hồi quyền:",
                    replyMarkup: new ForceReplyMarkup { InputFieldPlaceholder = "VD: 123456789" },
                    cancellationToken: cancellationToken
                );
                return;
            }
            
            // Lệnh: /list_user
            if (messageText == "/list_user")
            {
                if (!isAdmin)
                {
                    await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Chỉ admin mới có quyền thực hiện lệnh này.", cancellationToken: cancellationToken);
                    return;
                }
                
                using (var scope = _serviceProvider.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var users = await db.AllowedUsers.OrderByDescending(u => u.AddedAt).ToListAsync(cancellationToken);
                    
                    if (!users.Any())
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "📋 Chưa có user nào được cấp quyền.", cancellationToken: cancellationToken);
                        return;
                    }
                    
                    var userInfoList = new List<string>();
                    
                    foreach (var u in users)
                    {
                        string displayName = $"User {u.TelegramUserId}";
                        
                        try
                        {
                            // Fetch user info from Telegram
                            var chat = await botClient.GetChatAsync(u.TelegramUserId, cancellationToken);
                            
                            if (!string.IsNullOrEmpty(chat.FirstName))
                            {
                                displayName = chat.FirstName;
                                if (!string.IsNullOrEmpty(chat.LastName))
                                {
                                    displayName += $" {chat.LastName}";
                                }
                            }
                            else if (!string.IsNullOrEmpty(chat.Username))
                            {
                                displayName = $"@{chat.Username}";
                            }
                        }
                        catch
                        {
                            // If can't get user info, use ID as fallback
                        }
                        
                        userInfoList.Add($"{(u.IsAdmin ? "👑" : "👤")} {displayName} | ID: `{u.TelegramUserId}`");
                    }
                    
                    var userList = string.Join("\n", userInfoList);
                    
                    await botClient.SendTextMessageAsync(message.Chat.Id, 
                        $"📋 *Danh sách users:*\n\n{userList}\n\n👑 = Admin | 👤 = User",
                        parseMode: ParseMode.Markdown,
                        cancellationToken: cancellationToken);
                }
                return;
            }
            
            // Lệnh: /add_category
            if (messageText == "/add_category")
            {
                await botClient.SendTextMessageAsync(
                    chatId: message.Chat.Id,
                    text: "Nhập tên danh mục mới:",
                    replyMarkup: new ForceReplyMarkup { InputFieldPlaceholder = "VD: Ăn uống" },
                    cancellationToken: cancellationToken
                );
                return;
            }
            
            // Lệnh: /report
            if (messageText == "/report")
            {
                await botClient.SendTextMessageAsync(
                    chatId: message.Chat.Id,
                    text: "Nhập ngày bắt đầu (dd/MM/yyyy):",
                    replyMarkup: new ForceReplyMarkup { InputFieldPlaceholder = $"VD: {DateTime.Now.AddMonths(-1):dd/MM/yyyy}" },
                    cancellationToken: cancellationToken
                );
                return;
            }

            // Lệnh: /expense
            if (messageText == "/expense")
            {
                using (var scope = _serviceProvider.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    // Filter categories by user
                    var categories = await db.Categories
                        .Where(c => c.TelegramUserId == userId)
                        .ToListAsync(cancellationToken);

                    if (!categories.Any())
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "⚠️ Chưa có danh mục nào. Hãy dùng /add_category để tạo trước.", cancellationToken: cancellationToken);
                        return;
                    }

                    // Tạo các hàng nút bấm, mỗi hàng 3 nút
                    var buttons = categories
                        .Select(c => InlineKeyboardButton.WithCallbackData(c.Name, $"CAT_{c.Id}"))
                        .Chunk(3)
                        .Select(chunk => chunk.ToArray())
                        .ToList();

                    var keyboard = new InlineKeyboardMarkup(buttons);

                    await botClient.SendTextMessageAsync(message.Chat.Id, "Chọn danh mục chi tiêu:", replyMarkup: keyboard, cancellationToken: cancellationToken);
                }
                return;
            }
        }
    }
    
    private async Task<bool> IsUserAllowedAsync(long userId, CancellationToken cancellationToken)
    {
        using (var scope = _serviceProvider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.AllowedUsers.AnyAsync(u => u.TelegramUserId == userId, cancellationToken);
        }
    }
    
    private async Task<bool> IsUserAdminAsync(long userId, CancellationToken cancellationToken)
    {
        using (var scope = _serviceProvider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.AllowedUsers.AnyAsync(u => u.TelegramUserId == userId && u.IsAdmin, cancellationToken);
        }
    }

    private Task HandlePollingErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken cancellationToken)
    {
        _logger.LogError(exception, "Lỗi Telegram API");
        return Task.CompletedTask;
    }
}