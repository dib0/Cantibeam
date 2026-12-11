namespace Cantibeam.Portal.ViewModels;

/// <summary>Registers the view models. Each page (circuit) gets its own instances.</summary>
public static class ViewModelRegistration
{
    public static IServiceCollection AddPortalViewModels(this IServiceCollection services)
    {
        services.AddTransient<NavMenuViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<SchedulesViewModel>();
        services.AddTransient<ScheduleEditorViewModel>();
        services.AddTransient<SongsViewModel>();
        services.AddTransient<SongEditorViewModel>();
        services.AddTransient<LibraryViewModel>();
        services.AddTransient<StatisticsViewModel>();
        services.AddTransient<NotesViewModel>();
        services.AddTransient<OrganisationViewModel>();
        services.AddTransient<ProfileViewModel>();
        services.AddTransient<ConsentViewModel>();
        return services;
    }
}
