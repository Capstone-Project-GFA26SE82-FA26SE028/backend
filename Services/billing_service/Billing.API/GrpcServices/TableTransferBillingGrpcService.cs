using System.Security.Cryptography;
using System.Text;
using Backend.Contracts.Billing;
using Billing.BLL.Interfaces;
using Grpc.Core;

namespace Billing.API.GrpcServices;

public sealed class TableTransferBillingGrpcService(IBillService service, IConfiguration configuration, Billing.DAL.Interfaces.IPaymentCollectionRepository splits)
    : TableTransferBillingGrpc.TableTransferBillingGrpcBase
{
    private void Authenticate(ServerCallContext context)
    {
        var expected = configuration["TableTransfer:ServiceKey"];
        var supplied = context.RequestHeaders.GetValue("x-table-transfer-key") ?? "";
        if (string.IsNullOrEmpty(expected) || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied)))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Không có quyền kiểm tra hóa đơn nội bộ."));
        }
    }

    public override async Task<SplitBalanceReply> SplitBalance(TableTransferBillingRequest request, ServerCallContext context)
    {
        Authenticate(context);
        if (!Guid.TryParse(request.SourceSessionId, out var sessionId) || sessionId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Thiếu phiên bàn."));
        }
        var result = new SplitBalanceReply();
        foreach (var split in await splits.ListSessionSplitsAsync(sessionId, context.CancellationToken))
        {
            var totals = split.PaidAt.HasValue ? result.Paid : result.Reserved;
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<Billing.Common.DTOs.SessionItemCollectionDraftDTO>(split.Snapshot)!;
            foreach (var item in snapshot.Items)
            {
                var key = item.OrderItemRef.ToString();
                totals.TryGetValue(key, out var previous);
                totals[key] = checked(previous + item.Quantity);
            }
        }
        return result;
    }

    public override async Task<TableTransferBillingReply> Check(TableTransferBillingRequest request, ServerCallContext context)
    {
        Authenticate(context);
        if (!Guid.TryParse(request.SourceSessionId, out var source) || !Guid.TryParse(request.TargetSessionId, out var target)
            || source == Guid.Empty || target == Guid.Empty || source == target)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã phiên bàn không hợp lệ."));
        }
        return new TableTransferBillingReply
        {
            Allowed = await service.CanTransfer(source, target, context.CancellationToken)
        };
    }
}
