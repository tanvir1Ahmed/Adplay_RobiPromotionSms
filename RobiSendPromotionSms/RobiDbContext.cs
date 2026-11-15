using Microsoft.EntityFrameworkCore;

namespace RobiSendPromotionSms
{
    public class RobiDbContext : DbContext
    {
        public static string ConnectionString => DbConfig.ConnectionString;

        public DbSet<RobiAirtelNumberList> RobiAirtelNumberLists { get; set; }

        public DbSet<RobiSmsLog> RobiSmsLogs { get; set; }

        public RobiDbContext() { }

        public RobiDbContext(DbContextOptions<RobiDbContext> options) : base(options) { }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (!optionsBuilder.IsConfigured)
            {
                optionsBuilder.UseMySql(
                    ConnectionString,
                    ServerVersion.AutoDetect(ConnectionString));
            }
        }

        public async Task<List<string>> GetNumbersByIdRangeAsync()
        {
            return await RobiAirtelNumberLists
            //.OrderByDescending(x => x.Id)
            .Select(x => x.Numbers!)
            .ToListAsync();
        }

        public async Task<HashSet<string>> GetNumbersSentTodayAsync()
        {
            var numbers = await Database.SqlQueryRaw<string>(
                "SELECT RecieverNumber AS Value FROM RobiDOB.tbl_RobiSMSLog " +
                "WHERE CAST(Timestamp AS DATE) = CAST(NOW() AS DATE) AND SMSBody LIKE '%gamestar%' AND RecieverNumber IS NOT NULL")
                .ToListAsync();

            return numbers.Select(SmsSender.NormalizeMsisdn).ToHashSet();
        }

        public async Task<HashSet<string>> GetNumbersSentTodayAsync()
        {
            var numbers = await Database.SqlQueryRaw<string>(
                "SELECT RecieverNumber AS Value FROM RobiDOB.tbl_RobiSMSLog " +
                "WHERE CAST(Timestamp AS DATE) = CAST(NOW() AS DATE) AND SMSBody LIKE '%quizmaster%' AND RecieverNumber IS NOT NULL")
                .ToListAsync();

            return numbers.Select(SmsSender.NormalizeMsisdn).ToHashSet();
        }

        public async Task SaveSmsLogAsync(
            string recieverNumber,
            string smsBody,
            string status,
            string senderName = SmsSender.DefaultSenderAddress)
        {
            RobiSmsLogs.Add(new RobiSmsLog
            {
                SenderName = senderName,
                RecieverNumber = recieverNumber,
                SmsBody = smsBody,
                Status = status,
                Timestamp = DateTime.Now
            });

            await SaveChangesAsync();
        }
    }
}
