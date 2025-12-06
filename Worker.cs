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
            AllowedUpdates = Array.Empty<UpdateType>() // Nhận tất cả loại update
        };

        botClient.StartReceiving(
            updateHandler: HandleUpdateAsync,
            pollingErrorHandler: HandlePollingErrorAsync,
            receiverOptions: receiverOptions,
            cancellationToken: stoppingToken
        );

        await botClient.SetMyCommandsAsync(new[]
        {
            new BotCommand { Command = "expense", Description = "Thêm chi tiêu mới" },
            new BotCommand { Command = "add_category", Description = "Tạo danh mục mới" },
            new BotCommand { Command = "report", Description = "Xem báo cáo chi tiêu" }
        }, cancellationToken: stoppingToken);

        _logger.LogInformation("Bot đã khởi động và đang lắng nghe...");
        await Task.Delay(-1, stoppingToken);
    }

    private async Task HandleUpdateAsync(ITelegramBotClient botClient, Update update, CancellationToken cancellationToken)
    {
        // 1. XỬ LÝ KHI BẤM NÚT (CallbackQuery)
        if (update.Type == UpdateType.CallbackQuery)
        {
            var callback = update.CallbackQuery;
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
            // A. XỬ LÝ TRẢ LỜI (FORCE REPLY)
            if (message.ReplyToMessage?.From?.IsBot == true)
            {
                var question = message.ReplyToMessage.Text;

                // CASE 1: Thêm Category mới
                if (question.StartsWith("Nhập tên danh mục mới:"))
                {
                    using (var scope = _serviceProvider.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        
                        // Check trùng
                        bool exists = await db.Categories.AnyAsync(c => c.Name == messageText, cancellationToken);
                        if (!exists)
                        {
                            db.Categories.Add(new Category { Name = messageText });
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
                if (question.StartsWith("Nhập [Số tiền]")) 
                {
                    var parts = question.Split('#');
                    if (parts.Length >= 2)
                    {
                        // SỬA LỖI Ở ĐÂY:
                        // parts[1] đang là "5\nVí dụ:...", cần cắt lấy số 5 thôi.
                        // Ta split theo xuống dòng '\n' hoặc khoảng trắng để lấy phần đầu tiên
                        var idString = parts[1].Split(new[] { '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();

                        if (int.TryParse(idString, out int categoryId))
                        {
                            // Tách tiền và note: "50000 an sang"
                            var inputParts = messageText.Trim().Split(' ', 2);
                            var amountString = inputParts[0];
                            var note = inputParts.Length > 1 ? inputParts[1] : null;

                            // Sửa lại logic Parse tiền cho linh hoạt (chấp nhận cả 50k, 50.000)
                            // Ở đây ta dùng TryParse đơn giản trước
                            if (decimal.TryParse(amountString, out decimal amount))
                            {
                                using (var scope = _serviceProvider.CreateScope())
                                {
                                    // Lưu ý: Kiểm tra tên DbContext của bạn (AppDbContext hay ExpenseDbContext)
                                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                                    var category = await db.Categories.FindAsync(new object[] { categoryId }, cancellationToken);
                                    
                                    if (category != null)
                                    {
                                        db.Transactions.Add(new Transaction
                                        {
                                            TelegramUserId = message.From.Id,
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
                                        await botClient.SendTextMessageAsync(message.Chat.Id, "❌ Danh mục không tồn tại (có thể đã bị xóa).", cancellationToken: cancellationToken);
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
            }

            // B. XỬ LÝ CÁC CÂU LỆNH (COMMANDS)
            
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

            // Lệnh: /expense
            if (messageText == "/expense")
            {
                using (var scope = _serviceProvider.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var categories = await db.Categories.ToListAsync(cancellationToken);

                    if (!categories.Any())
                    {
                        await botClient.SendTextMessageAsync(message.Chat.Id, "⚠️ Chưa có danh mục nào. Hãy dùng /add_category để tạo trước.", cancellationToken: cancellationToken);
                        return;
                    }

                    // Tạo các hàng nút bấm, mỗi hàng 2 nút
                    var buttons = categories
                        .Select(c => InlineKeyboardButton.WithCallbackData(c.Name, $"CAT_{c.Id}"))
                        .Chunk(2)
                        .Select(chunk => chunk.ToArray())
                        .ToList();

                    var keyboard = new InlineKeyboardMarkup(buttons);

                    await botClient.SendTextMessageAsync(message.Chat.Id, "Chọn danh mục chi tiêu:", replyMarkup: keyboard, cancellationToken: cancellationToken);
                }
                return;
            }
        }
    }

    private Task HandlePollingErrorAsync(ITelegramBotClient botClient, Exception exception, CancellationToken cancellationToken)
    {
        _logger.LogError(exception, "Lỗi Telegram API");
        return Task.CompletedTask;
    }
}