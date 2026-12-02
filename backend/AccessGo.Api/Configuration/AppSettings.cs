namespace AccessGo.Api.Configuration;

/// <summary>
/// Strongly-typed application settings mirrored from backend/app/config.py.
/// </summary>
public sealed class AppSettings
{
    public string SupabaseUrl { get; init; } = string.Empty;
    public string SupabaseAnonKey { get; init; } = string.Empty;
    public string SupabaseServiceRoleKey { get; init; } = string.Empty;
    public string FrontendOrigins { get; init; } = "http://localhost:5173";
    public string ChennaiGtfsPath { get; init; } = string.Empty;

    public string[] Origins =>
        FrontendOrigins
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static AppSettings FromConfiguration(IConfiguration configuration) => new()
    {
        SupabaseUrl = configuration["SUPABASE_URL"] ?? string.Empty,
        SupabaseAnonKey = configuration["SUPABASE_ANON_KEY"] ?? string.Empty,
        SupabaseServiceRoleKey = configuration["SUPABASE_SERVICE_ROLE_KEY"] ?? string.Empty,
        FrontendOrigins = configuration["FRONTEND_ORIGINS"] ?? "http://localhost:5173",
        ChennaiGtfsPath = configuration["CHENNAI_GTFS_PATH"] ?? string.Empty,
    };
}
