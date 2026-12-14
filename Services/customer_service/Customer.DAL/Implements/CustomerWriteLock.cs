using System.Data;
using System.Security.Cryptography;
using System.Text;
using Customer.Common.Exceptions;
using Customer.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Customer.DAL.Implements;

internal static class CustomerWriteLock
{
    public static async Task Acquire(CustomerDbContext db, string key, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Customer write lock requires a transaction.");
        }

        if (!db.Database.IsSqlServer())
        {
            return;
        }

        var resource = new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = "Customer:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
        };
        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await db.Database.ExecuteSqlRawAsync("EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;", [result, resource], ct);
        if ((int)result.Value < 0)
        {
            throw new CustomerException(409, "Thông tin thành viên đang được xử lý. Vui lòng thử lại.");
        }
    }
}
