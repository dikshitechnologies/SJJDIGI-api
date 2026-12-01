using JEWELLBISREACT.DBConnection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
namespace CHITSCHEME.Controllers.Reports
{
    [Route("api/[controller]")]
    [ApiController]
    public class DaywiseActivityV2Controller : ControllerBase
    {
        private readonly string connectionString;

        public DaywiseActivityV2Controller(
            IConfiguration? configuration = null)
        {
            connectionString =
                configuration?.GetConnectionString("DefaultConnection")
                ?? DBHelper.GetConnection();
        }

        [HttpGet("GetUserActivity")]
        public async Task<IActionResult> GetUserActivity(
            [FromQuery] DateTime fromDate,
            [FromQuery] DateTime toDate,
            [FromQuery] string parentCode = "0000100044",
            [FromQuery] string filterType = "ALL",
            [FromQuery] string paymentFilter = "ALL",
            [FromQuery] string activityFilter = "ALL",
            [FromQuery] int pageNumber = 1,
            [FromQuery] int pageSize = 20)
        {
            try
            {
                // =========================================
                // INPUT VALIDATION
                // =========================================

                if (fromDate == DateTime.MinValue ||
                    toDate == DateTime.MinValue)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "From date and to date are required."
                    });
                }

                if (fromDate.Date > toDate.Date)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "From date cannot be greater than to date."
                    });
                }

                if (pageNumber < 1 || pageSize < 1 || pageSize > 100)
                    return BadRequest(new { success = false, message = "pageNumber must be >= 1 and pageSize must be between 1 and 100." });

                long offset = ((long)pageNumber - 1) * pageSize;

                filterType = filterType.Trim().ToUpperInvariant();
                paymentFilter = paymentFilter.Trim().ToUpperInvariant();
                activityFilter = activityFilter.Trim().ToUpperInvariant();

                if (string.IsNullOrWhiteSpace(parentCode) ||
                    parentCode.Length > 20)
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid parent code."
                    });
                }

                if (filterType != "ALL" &&
                    filterType != "DIGI" &&
                    filterType != "SCHEME")
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid filter type."
                    });
                }

                if (paymentFilter != "ALL" &&
                    paymentFilter != "ONLINE" &&
                    paymentFilter != "OFFLINE")
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid payment filter."
                    });
                }

                if (activityFilter != "ALL" &&
                    activityFilter != "SCHEME JOINED" &&
                    activityFilter != "PAYMENT DONE")
                {
                    return BadRequest(new
                    {
                        success = false,
                        message = "Invalid activity filter."
                    });
                }

                // =========================================
                // SQL QUERY
                // =========================================

                string query = @"

;WITH FilteredParty AS
(
    SELECT
        C.fCode,
        C.fAcname,
        C.fPhone,
        C.FDATE,
        C.FID,
        C.fDigiType,
        C.fParent,
        C.fCompCode,
        C.fAmount,
        C.fDue,

        P.fCode AS SchemeCode,
        P.fAcname AS SchemeName

    FROM Party C

    LEFT JOIN Party P
        ON P.fParent = LEFT(
            C.fParent,
            LEN(C.fParent) - 5
        )
        AND P.fAclevel = 3
        AND P.fParent LIKE @ParentCode + '%'

    WHERE C.fAclevel = -4
      AND C.fParent LIKE @ParentCode + '%'

      AND
      (
          @FilterType = 'ALL'

          OR
          (
              @FilterType = 'DIGI'
              AND C.fDigiType IN ('DG', 'DS')
          )

          OR
          (
              @FilterType = 'SCHEME'
              AND ISNULL(C.fDigiType, '')
                  NOT IN ('DG', 'DS')
          )
      )
),

UserActivity AS
(
    -- =========================================
    -- 1. SCHEME JOINED
    -- =========================================

    SELECT
        C.FDATE AS ActivityDate,
        C.fCode AS CustomerCode,
        C.fAcname AS CustomerName,
        C.fPhone AS PhoneNumber,

        C.FID AS SchemeID,
        C.SchemeCode,
        C.SchemeName,
        C.fDigiType AS SchemeType,

        'SCHEME JOINED' AS ActivityType,
        'Joined the scheme' AS ActivityDescription,

        C.fAmount AS Amount,

        CAST(NULL AS INT) AS DueNo,
        CAST(NULL AS VARCHAR(20)) AS VoucherNo,
        CAST(NULL AS VARCHAR(100)) AS PaymentMode,
        CAST(NULL AS VARCHAR(20)) AS PaymentType,

        1 AS ActivityOrder,
        C.fCompCode AS CompanyCode,
        CAST(NULL AS BIGINT) AS LedgerID

    FROM FilteredParty C

    WHERE C.FDATE >= @FromDate
      AND C.FDATE < DATEADD(DAY, 1, @ToDate)

    UNION ALL

    -- =========================================
    -- 2. PAYMENT DONE
    -- =========================================

    SELECT
        DATEADD(
            SECOND,
            DATEDIFF(
                SECOND,
                CAST('00:00:00' AS TIME),
                CAST(
                    ISNULL(B.fTime, B.fVouchdt)
                    AS TIME
                )
            ),
            CAST(CAST(B.fVouchdt AS DATE) AS DATETIME)
        ) AS ActivityDate,

        C.fCode AS CustomerCode,
        C.fAcname AS CustomerName,
        C.fPhone AS PhoneNumber,

        C.FID AS SchemeID,
        C.SchemeCode,
        C.SchemeName,
        C.fDigiType AS SchemeType,

        'PAYMENT DONE' AS ActivityType,

        -- Due Description

        CASE
            WHEN L.FDUE IS NULL OR L.FDUE <= 0
                THEN 'Payment completed'

            ELSE CONCAT(
                L.FDUE,

                CASE
                    WHEN L.FDUE % 100 IN (11, 12, 13)
                        THEN 'th'

                    WHEN L.FDUE % 10 = 1 THEN 'st'
                    WHEN L.FDUE % 10 = 2 THEN 'nd'
                    WHEN L.FDUE % 10 = 3 THEN 'rd'

                    ELSE 'th'
                END,

                ' Due Paid'
            )
        END AS ActivityDescription,

        B.fBillAmt AS Amount,
        L.FDUE AS DueNo,
        B.fVouchno AS VoucherNo,

        -- =====================================
        -- PAYMENT MODE
        -- =====================================

        CASE
            WHEN B.FONLINE = 'Y'
                THEN 'UPI'

            WHEN ISNULL(B.FONLINE, '') = ''
                THEN COALESCE(
                    NULLIF(
                        CONCAT_WS(
                            ' + ',

                            CASE
                                WHEN ISNULL(B.FCASH, 0) > 0
                                    THEN 'CASH'
                            END,

                            CASE
                                WHEN ISNULL(B.FCARD, 0) > 0
                                    THEN 'CARD'
                            END,

                            CASE
                                WHEN ISNULL(B.FUPI, 0) > 0
                                    THEN 'UPI'
                            END,

                            CASE
                                WHEN ISNULL(B.FNEFT, 0) > 0
                                    THEN 'NEFT'
                            END
                        ),
                        ''
                    ),
                    'UNKNOWN'
                )

            ELSE 'UNKNOWN'

        END AS PaymentMode,

        -- =====================================
        -- PAYMENT TYPE
        -- =====================================

        CASE
            WHEN B.FONLINE = 'Y'
                THEN 'ONLINE'

            WHEN ISNULL(B.FONLINE, '') = ''
                THEN 'OFFLINE'

            ELSE 'UNKNOWN'

        END AS PaymentType,

        2 AS ActivityOrder,
        C.fCompCode AS CompanyCode,
        L.ID AS LedgerID

    FROM FilteredParty C

    INNER JOIN BLEDGER B
        ON B.fCucode = C.fCode
        AND B.fCompCode = C.fCompCode

    INNER JOIN LEDGER L
        ON L.FID = C.FID
        AND L.fVrNo = B.fVouchno
        AND L.fCompCode = B.fCompCode
        AND L.fType = B.fvType
        AND L.fDate = B.fVouchdt
        AND L.fCrDb = 'DR'
        AND L.fRefCode = C.fCode

    WHERE B.fvType = 'CT'
      AND B.fVouchdt >= @FromDate
      AND B.fVouchdt < DATEADD(DAY, 1, @ToDate)

      AND
      (
          B.FONLINE = 'Y'

          OR
          (
              ISNULL(B.FONLINE, '') = ''

              AND
              (
                  ISNULL(B.FCASH, 0) > 0
                  OR ISNULL(B.FCARD, 0) > 0
                  OR ISNULL(B.FUPI, 0) > 0
                  OR ISNULL(B.FNEFT, 0) > 0
              )
          )
      )
)

-- =============================================
-- FILTERED ACTIVITIES AND PAGINATION
-- =============================================
SELECT * INTO #FilteredActivity
FROM UserActivity
WHERE (@ActivityFilter = 'ALL' OR ActivityType = @ActivityFilter)
  AND (@PaymentFilter = 'ALL' OR ActivityType = 'SCHEME JOINED'
       OR PaymentType = @PaymentFilter);

-- Result set 1: Summary across all filtered records
SELECT
    COUNT_BIG(*) AS TotalRecords,
    COUNT_BIG(CASE WHEN ActivityType = 'SCHEME JOINED' THEN 1 END) AS SchemeJoinedCount,
    COUNT_BIG(CASE WHEN ActivityType = 'PAYMENT DONE' THEN 1 END) AS PaymentDoneCount,
    COUNT_BIG(CASE WHEN PaymentType = 'ONLINE' THEN 1 END) AS OnlinePaymentCount,
    COUNT_BIG(CASE WHEN PaymentType = 'OFFLINE' THEN 1 END) AS OfflinePaymentCount,
    COALESCE(SUM(CASE WHEN ActivityType = 'PAYMENT DONE' THEN CAST(Amount AS DECIMAL(38, 4)) ELSE 0 END), 0) AS TotalPaymentAmount,
    COALESCE(SUM(CASE WHEN PaymentType = 'ONLINE' THEN CAST(Amount AS DECIMAL(38, 4)) ELSE 0 END), 0) AS OnlinePaymentAmount,
    COALESCE(SUM(CASE WHEN PaymentType = 'OFFLINE' THEN CAST(Amount AS DECIMAL(38, 4)) ELSE 0 END), 0) AS OfflinePaymentAmount
FROM #FilteredActivity;

-- Result set 2: Requested page only
SELECT ActivityDate, CustomerCode, CustomerName, PhoneNumber,
       SchemeID, SchemeCode, SchemeName, SchemeType, ActivityType,
       ActivityDescription, Amount, DueNo, VoucherNo, PaymentMode, PaymentType
FROM #FilteredActivity
ORDER BY ActivityDate DESC, ActivityOrder DESC, CustomerCode,
         SchemeID, VoucherNo, DueNo, CompanyCode, LedgerID
OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;

DROP TABLE #FilteredActivity;
";

                // =========================================
                // DATABASE CONNECTION
                // =========================================

                var activities = new List<object>();

                long totalRecords = 0;
                long schemeJoinedCount = 0;
                long paymentDoneCount = 0;
                long onlinePaymentCount = 0;
                long offlinePaymentCount = 0;

                decimal totalPaymentAmount = 0;
                decimal onlinePaymentAmount = 0;
                decimal offlinePaymentAmount = 0;

                using (SqlConnection con =
                    new SqlConnection(connectionString))
                {
                    await con.OpenAsync(
                        HttpContext.RequestAborted);

                    using (SqlCommand cmd =
                        new SqlCommand(query, con))
                    {
                        cmd.CommandTimeout = 120;

                        // SQL Parameters

                        cmd.Parameters.Add(
                            "@ParentCode",
                            SqlDbType.VarChar, 20
                        ).Value = parentCode.Trim();

                        cmd.Parameters.Add(
                            "@FromDate",
                            SqlDbType.Date
                        ).Value = fromDate.Date;

                        cmd.Parameters.Add(
                            "@ToDate",
                            SqlDbType.Date
                        ).Value = toDate.Date;

                        cmd.Parameters.Add(
                            "@FilterType",
                            SqlDbType.VarChar, 20
                        ).Value = filterType;

                        cmd.Parameters.Add(
                            "@PaymentFilter",
                            SqlDbType.VarChar, 20
                        ).Value = paymentFilter;

                        cmd.Parameters.Add(
                            "@ActivityFilter",
                            SqlDbType.VarChar, 20
                        ).Value = activityFilter;

                        cmd.Parameters.Add("@Offset", SqlDbType.BigInt).Value = offset;
                        cmd.Parameters.Add("@PageSize", SqlDbType.Int).Value = pageSize;

                        using (SqlDataReader reader =
                            await cmd.ExecuteReaderAsync(
                                HttpContext.RequestAborted))
                        {
                            // Read summary before reading the paginated data.
                            if (await reader.ReadAsync(HttpContext.RequestAborted))
                            {
                                totalRecords = Convert.ToInt64(reader["TotalRecords"]);
                                schemeJoinedCount = Convert.ToInt64(reader["SchemeJoinedCount"]);
                                paymentDoneCount = Convert.ToInt64(reader["PaymentDoneCount"]);
                                onlinePaymentCount = Convert.ToInt64(reader["OnlinePaymentCount"]);
                                offlinePaymentCount = Convert.ToInt64(reader["OfflinePaymentCount"]);
                                totalPaymentAmount = Convert.ToDecimal(reader["TotalPaymentAmount"]);
                                onlinePaymentAmount = Convert.ToDecimal(reader["OnlinePaymentAmount"]);
                                offlinePaymentAmount = Convert.ToDecimal(reader["OfflinePaymentAmount"]);
                            }

                            await reader.NextResultAsync(HttpContext.RequestAborted);

                            while (await reader.ReadAsync(
                                HttpContext.RequestAborted))
                            {
                                string activityType =
                                    GetString(reader, "ActivityType")
                                    ?? "";

                                string? paymentType =
                                    GetString(reader, "PaymentType");

                                decimal amount =
                                    reader["Amount"] == DBNull.Value
                                    ? 0
                                    : Convert.ToDecimal(
                                        reader["Amount"]);

                                // =========================
                                // ACTIVITY RESPONSE
                                // =========================

                                activities.Add(new
                                {
                                    activityDate =
                                        reader["ActivityDate"]
                                            == DBNull.Value
                                        ? (DateTime?)null
                                        : Convert.ToDateTime(
                                            reader["ActivityDate"]),

                                    customerCode =
                                        GetString(
                                            reader, "CustomerCode"),

                                    customerName =
                                        GetString(
                                            reader, "CustomerName"),

                                    phoneNumber =
                                        GetString(
                                            reader, "PhoneNumber"),

                                    schemeId =
                                        GetString(
                                            reader, "SchemeID"),

                                    schemeCode =
                                        GetString(
                                            reader, "SchemeCode"),

                                    schemeName =
                                        GetString(
                                            reader, "SchemeName"),

                                    schemeType =
                                        GetString(
                                            reader, "SchemeType"),

                                    activityType = activityType,

                                    activityDescription =
                                        GetString(
                                            reader,
                                            "ActivityDescription"),

                                    amount = amount,

                                    dueNo =
                                        reader["DueNo"] == DBNull.Value
                                        ? (int?)null
                                        : Convert.ToInt32(
                                            reader["DueNo"]),

                                    voucherNo =
                                        GetString(
                                            reader, "VoucherNo"),

                                    paymentMode =
                                        GetString(
                                            reader, "PaymentMode"),

                                    paymentType = paymentType
                                });
                            }
                        }
                    }
                }

                // =========================================
                // FINAL API RESPONSE
                // =========================================

                long totalPages = totalRecords / pageSize + (totalRecords % pageSize == 0 ? 0 : 1);

                return Ok(new
                {
                    success = true,
                    message = "User activity fetched successfully.",

                    filters = new
                    {
                        parentCode,
                        fromDate = fromDate.ToString("yyyy-MM-dd"),
                        toDate = toDate.ToString("yyyy-MM-dd"),
                        filterType,
                        paymentFilter,
                        activityFilter
                    },

                    pagination = new
                    {
                        pageNumber,
                        pageSize,
                        totalRecords,
                        totalPages,
                        returnedRecords = activities.Count,
                        hasNextPage = pageNumber < totalPages,
                        hasPreviousPage = pageNumber > 1 && totalPages > 0
                    },

                    summary = new
                    {
                        totalActivities = totalRecords,

                        schemeJoinedCount,
                        paymentDoneCount,

                        onlinePaymentCount,
                        offlinePaymentCount,

                        totalPaymentAmount,
                        onlinePaymentAmount,
                        offlinePaymentAmount
                    },

                    data = activities
                });
            }
            catch (OperationCanceledException)
                when (HttpContext.RequestAborted.IsCancellationRequested)
            {
                return StatusCode(499);
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "An error occurred while fetching user activity."
                });
            }
        }

        // =========================================
        // NULL SAFE STRING CONVERSION
        // =========================================

        private static string? GetString(
            SqlDataReader reader,
            string columnName)
        {
            return reader[columnName] == DBNull.Value
                ? null
                : Convert.ToString(reader[columnName])?.Trim();
        }
    }
}