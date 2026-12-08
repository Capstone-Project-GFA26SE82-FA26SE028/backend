using System.Globalization;
using Billing.Common.Exceptions;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Billing.API.GrpcServices;

public sealed class BillingInterceptor(ILogger<BillingInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (BillingException error)
        {
            var status = error.StatusCode switch
            {
                400 => StatusCode.InvalidArgument,
                401 => StatusCode.Unauthenticated,
                403 => StatusCode.PermissionDenied,
                404 => StatusCode.NotFound,
                409 => StatusCode.AlreadyExists,
                _ => StatusCode.Unavailable
            };
            var trailers = new Metadata();
            if (error.Code is not null)
            {
                trailers.Add("billing-error-code", error.Code);
            }

            if (error.Amount.HasValue)
            {
                trailers.Add("billing-error-amount", error.Amount.Value.ToString(CultureInfo.InvariantCulture));
            }

            throw new RpcException(new Status(status, error.Message), trailers);
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
        {
            throw new RpcException(new Status(StatusCode.Aborted, "Dữ liệu vừa thay đổi. Vui lòng tải lại và thử lại cùng khóa."),
                new Metadata { { "billing-error-code", "ConcurrentChange" } });
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException error) when
            (error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 or 1205 })
        {
            throw new RpcException(new Status(StatusCode.Aborted, "Yêu cầu đang được xử lý đồng thời. Thử lại cùng khóa."),
                new Metadata { { "billing-error-code", "ConcurrentChange" } });
        }
        catch (Microsoft.Data.SqlClient.SqlException error) when (error.Number is 1205 or 1222)
        {
            throw new RpcException(new Status(StatusCode.Aborted, "Yêu cầu đang được xử lý đồng thời. Thử lại cùng khóa."),
                new Metadata { { "billing-error-code", "ConcurrentChange" } });
        }
        catch (Shared.Persistence.RestaurantIsolation.RestaurantScopeException error)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, error.Message));
        }
        catch (RpcException)
        {
            throw;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.Cancelled, "Yêu cầu đã bị hủy."));
        }
        catch (Exception error)
        {
            logger.LogError(error, "Yêu cầu RPC thanh toán thất bại: {Method}", context.Method);
            throw new RpcException(new Status(StatusCode.Internal, "Không thể xử lý yêu cầu thanh toán."));
        }
    }
}
