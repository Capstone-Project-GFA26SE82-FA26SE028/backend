using Restaurant.BLL.Interfaces;
using Restaurant.Common.DTOs;
using Restaurant.Common.Exceptions;
using Restaurant.DAL.Interfaces;
using Entity = Restaurant.DAL.Models.Table;

namespace Restaurant.BLL.Implements;

public sealed class TableService(ITableRepository repository, IAreaRepository areas,
    IManagementTransaction transaction, ILayoutManagementAccess access, ITableSessionOrderAccess waiterAccess,
    IRestaurantStaffRepository staff, IStaffIdentity identity, IRestaurantDataScopeService dataScope) : ITableService
{
    public async Task<PageResult<ServiceTableDto>> GetServiceTables(ListQuery query, CancellationToken ct)
    {
        var actor = await identity.GetCurrentAsync(ct);
        var cashier = !actor.IsAdministrator && actor.RoleId == "cashier";
        var userId = cashier ? actor.UserId : await waiterAccess.RequireStaffAsync(ct);
        ManagementValidation.Query(query);
        var assigned = await staff.GetRestaurantIdsAsync(userId, ct);
        if (cashier && actor.RestaurantId.HasValue)
        {
            assigned = assigned.Where(id => id == actor.RestaurantId.Value).ToArray();
        }
        if (query.RestaurantId.HasValue && !assigned.Contains(query.RestaurantId.Value))
        {
            throw new ManagementException(403, "Bạn không được phân công tại nhà hàng này.");
        }

        var page = await repository.GetServicePageAsync(query, assigned, ct);
        return new PageResult<ServiceTableDto>
        {
            Items = page.Items.Select(table => new ServiceTableDto
            {
                TableId = table.TableId,
                TableCode = table.TableCode,
                AreaId = table.AreaId,
                AreaName = table.Area.AreaName,
                RestaurantId = table.Area.RestaurantId,
                CleaningStatus = table.CleaningStatus,
                OpenSessionIds = table.SessionTables.Select(link => link.TableSessionId).Distinct().ToList()
            }).ToList(),
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize
        };
    }

    public async Task<PageResult<TableDto>> GetAll(ListQuery query, CancellationToken ct)
    {
        await access.RequireManager(ct);
        ManagementValidation.Query(query);
        query.RestaurantId = await access.RequireRestaurant(query.RestaurantId, ct);
        var page = await repository.GetPageAsync(query, ct);
        return new PageResult<TableDto>
        {
            Items = page.Items.Select(Map).ToList(),
            TotalCount = page.TotalCount,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<TableDto> GetById(Guid id, CancellationToken ct)
    {
        await access.RequireManager(ct);
        return Map(await Find(id, ct));
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetDisplayCodes(Guid? restaurantId, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length > 100 || ids.Contains(Guid.Empty))
        {
            throw new ManagementException(400, "Chỉ tra cứu tối đa 100 mã bàn hợp lệ mỗi lần.");
        }

        var scope = await dataScope.Resolve(restaurantId, null, "", false, ct);
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return await repository.GetDisplayCodesAsync(scope, ids, ct);
    }

    public Task<TableDto> Create(TableWriteDto body, CancellationToken ct)
    {
        return Save(null, body, ct);
    }

    public Task<TableDto> Update(Guid id, TableWriteDto body, CancellationToken ct)
    {
        return Save(id, body, ct);
    }

    private async Task<TableDto> Save(Guid? id, TableWriteDto body, CancellationToken ct)
    {
        await access.RequireManager(ct);
        var code = ManagementValidation.Required(body.TableCode, 50, "Mã bàn");
        if (body.Capacity <= 0 || !ValidPosition(body.PositionX) || !ValidPosition(body.PositionY))
        {
            throw new ManagementException(400, "Sức chứa phải là số nguyên dương; tọa độ tối đa 8 chữ số nguyên và 2 chữ số thập phân.");
        }

        var entity = await transaction.ExecuteAsync(async () =>
        {
            var area = await ActiveArea(body.AreaId, ct);
            var item = id.HasValue ? await Find(id.Value, ct) : new Entity
            {
                TableId = Guid.NewGuid(),
                AreaId = area.AreaId,
                Area = area,
                IsActive = true,
                CleaningStatus = "Clean"
            };
            if (id.HasValue)
            {
                ManagementValidation.Version(item.Version, body.Version);
                await EnsureIdle(item.TableId, ct);
                if (area.RestaurantId != item.Area.RestaurantId)
                {
                    throw new ManagementException(409, "Không thể chuyển bàn sang nhà hàng khác.");
                }
            }

            if (await repository.CodeExistsAsync(area.RestaurantId, code, item.TableId, ct))
            {
                throw new ManagementException(409, "Mã bàn đã tồn tại trong nhà hàng này.");
            }

            item.AreaId = area.AreaId;
            item.Area = area;
            item.TableCode = code;
            item.Capacity = body.Capacity;
            item.PositionX = body.PositionX;
            item.PositionY = body.PositionY;
            if (!id.HasValue)
            {
                repository.Add(item);
            }

            return item;
        }, ct);
        return Map(entity);
    }

    public async Task<TableDto> AssignArea(Guid id, AssignAreaDto body, CancellationToken ct)
    {
        await access.RequireManager(ct);
        var entity = await transaction.ExecuteAsync(async () =>
        {
            var item = await Find(id, ct);
            ManagementValidation.Version(item.Version, body.Version);
            await EnsureIdle(id, ct);
            var area = await ActiveArea(body.AreaId, ct);
            if (area.RestaurantId != item.Area.RestaurantId)
            {
                throw new ManagementException(409, "Không thể chuyển bàn sang nhà hàng khác.");
            }

            if (await repository.CodeExistsAsync(area.RestaurantId, item.TableCode, item.TableId, ct))
            {
                throw new ManagementException(409, "Mã bàn đã tồn tại trong nhà hàng đích.");
            }

            item.Area = area;
            item.AreaId = area.AreaId;
            return item;
        }, ct);
        return Map(entity);
    }

    public async Task<TableDto> SetStatus(Guid id, StatusDto body, CancellationToken ct)
    {
        await access.RequireManager(ct);
        var entity = await transaction.ExecuteAsync(async () =>
        {
            var item = await Find(id, ct);
            ManagementValidation.Version(item.Version, body.Version);
            if (!body.IsActive)
            {
                await EnsureIdle(id, ct);
            }
            else
            {
                await ActiveArea(item.AreaId, ct);
            }

            item.IsActive = body.IsActive;
            return item;
        }, ct);
        return Map(entity);
    }

    public async Task Delete(Guid id, string version, CancellationToken ct)
    {
        await access.RequireManager(ct);
        await transaction.ExecuteAsync(async () =>
        {
            var item = await Find(id, ct);
            ManagementValidation.Version(item.Version, version);
            if (await repository.HasHistoryAsync(id, ct))
            {
                throw new ManagementException(409, "Bàn đã có mã QR, đặt bàn hoặc lịch sử phục vụ. Vui lòng ngưng kích hoạt thay vì xóa.");
            }

            repository.Delete(item);
            return true;
        }, ct);
    }

    private async Task<Entity> Find(Guid id, CancellationToken ct)
    {
        var table = await repository.GetByIdAsync(id, ct) ?? throw new ManagementException(404, "Không tìm thấy bàn.");
        await access.RequireRestaurant(table.Area.RestaurantId, ct);
        return table;
    }

    private async Task<global::Restaurant.DAL.Models.Area> ActiveArea(Guid id, CancellationToken ct)
    {
        var area = await areas.GetByIdAsync(id, ct) ?? throw new ManagementException(404, "Không tìm thấy khu vực.");
        await access.RequireRestaurant(area.RestaurantId, ct);
        if (!area.IsActive)
        {
            throw new ManagementException(409, "Khu vực đang ngừng hoạt động.");
        }

        return area;
    }

    private async Task EnsureIdle(Guid id, CancellationToken ct)
    {
        if (await repository.HasOpenSessionAsync(id, ct))
        {
            throw new ManagementException(409, "Bàn đang có phiên phục vụ chưa đóng.");
        }
    }

    private static bool ValidPosition(decimal? value)
    {
        return !value.HasValue || (value.Value >= -99999999.99m && value.Value <= 99999999.99m
            && decimal.Round(value.Value, 2) == value.Value);
    }

    internal static TableDto Map(Entity item)
    {
        return new TableDto
        {
            TableId = item.TableId,
            AreaId = item.AreaId,
            TableCode = item.TableCode,
            Capacity = item.Capacity,
            PositionX = item.PositionX,
            PositionY = item.PositionY,
            IsActive = item.IsActive,
            CleaningStatus = item.CleaningStatus,
            Version = Convert.ToBase64String(item.Version)
        };
    }
}
