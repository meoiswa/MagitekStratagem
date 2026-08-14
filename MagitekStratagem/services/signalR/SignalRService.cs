using System.Diagnostics;
using Microsoft.AspNetCore.SignalR.Client;

namespace MagitekStratagemPlugin
{
  public sealed class SignalRService
  {
    private readonly Dictionary<string, TrackerService> trackers = new();
    private readonly HubConnection connection;
    private Process? serverProcess;

    public HubConnectionState State => connection.State;
    public TrackerService? ActiveTracker { get; private set; }
    public FileInfo AssemblyLocation { get; }
    public Configuration Configuration { get; }

    public SignalRService(
      FileInfo assemblyLocation,
      Configuration configuration)
    {
      AssemblyLocation = assemblyLocation;
      Configuration = configuration;

      connection = new HubConnectionBuilder()
                .WithUrl("http://localhost:44244/hub")
                .WithAutomaticReconnect()
                .Build();


      connection.On("TrackerGazeUpdate", (string fullName, long timestamp, float gazeX, float gazeY) =>
      {
        GetOrCreateTracker(fullName).ProcessGaze(timestamp, gazeX, gazeY);
      });

      connection.On("TrackerHeadUpdate", (string fullName, long timestamp, float posX, float posY, float posZ, float pitch, float yaw, float roll) =>
      {
        GetOrCreateTracker(fullName).ProcessHeadPose(timestamp, posX, posY, posZ, pitch, yaw, roll);
      });

      connection.On("TrackerServices", (TrackerServiceData[] services) =>
      {
        foreach (var service in services)
        {
          Service.PluginLog.Debug($"TrackerServices: {service.FullName} {service.Name}");
          var tracker = GetOrCreateTracker(service.FullName, service.Name);
        }
      });

      connection.On("TrackingStarted", (string fullName) =>
      {
        Service.PluginLog.Debug($"TrackingStarted: {fullName}");
        GetOrCreateTracker(fullName).Process(true);
      });

      connection.On("TrackingStopped", (string fullName) =>
      {
        Service.PluginLog.Debug($"TrackingStopped: {fullName}");
        GetOrCreateTracker(fullName).Process(false);
      });

      RunServer();
      _ = Start();
    }

    public void RunServer()
    {
      KillServer();

      var path = AssemblyLocation.FullName.Replace(".dll", ".exe");
      Service.PluginLog.Info("Starting server process at " + path);
      serverProcess = new Process
      {
        StartInfo = new ProcessStartInfo
        {
          FileName = path,
          UseShellExecute = false,
          CreateNoWindow = true,
          WorkingDirectory = Path.Combine(AssemblyLocation.DirectoryName!, "server"),
        }
      };
      try
      {
        serverProcess.Start();
      }
      catch (Exception ex)
      {
        Service.PluginLog.Error(ex, "Failed to start server process");
      }
    }

    public void KillServer()
    {
      if (serverProcess != null && !serverProcess.HasExited)
      {
        try
        {
          serverProcess.Kill();
        }
        catch (Exception ex)
        {
          Service.PluginLog.Error(ex, "Failed to kill existing server process");
        }
      }

      serverProcess = null;
    }

    public async Task Start()
    {
      Service.PluginLog.Debug("Start");

      if (serverProcess == null || serverProcess.HasExited)
      {
        RunServer();
      }

      if (connection.State == HubConnectionState.Disconnected)
      {
        try
        {
          await connection.StartAsync();
        }
        catch (Exception ex)
        {
          Service.PluginLog.Error(ex, "Failed to start SignalR connection");
          return;
        }
        await GetTrackerServices();
      }
    }

    public void Update()
    {
      if (ActiveTracker == null || ActiveTracker.FullName != Configuration.SelectedTrackerFullName)
      {
        if (ActiveTracker != null)
        {
          _ = StopTracking(ActiveTracker);
          ActiveTracker = null;
        }

        if (Configuration.SelectedTrackerFullName != string.Empty)
        {
          ActiveTracker = GetTracker(Configuration.SelectedTrackerFullName);
        }
      }

      if (ActiveTracker != null && !ActiveTracker.IsTracking)
      {
        _ = StartTracking(ActiveTracker);
      }
    }

    public IEnumerable<TrackerService> GetTrackers()
    {
      return trackers.Values;
    }

    public void RefreshServices()
    {
      if (connection.State == HubConnectionState.Connected)
      {
        connection.InvokeAsync("GetTrackerServices").ContinueWith(task =>
        {
          if (task.IsFaulted)
          {
            Service.PluginLog.Error(task.Exception, "Failed to refresh tracker services");
          }
        });
      }
    }

    public async Task UpdateOpentrackPort(int port)
    {
      if (connection.State != HubConnectionState.Connected)
      {
        return;
      }

      try
      {
        await connection.InvokeAsync("SetOpentrackPort", port);
      }
      catch (Exception ex)
      {
        Service.PluginLog.Error(ex, "Failed to update OpenTrack port");
      }
    }

    public async Task StartTracking(TrackerService service)
    {
      Service.PluginLog.Debug($"StartTracking: {service.FullName}");
      if (connection.State == HubConnectionState.Connected && !service.IsTracking && !service.PendingRequest)
      {
        service.PendingRequest = true;
        await connection.InvokeAsync("StartTracking", service.FullName, Configuration.OpentrackPort);
      }
    }

    public async Task StopTracking(TrackerService service)
    {
      Service.PluginLog.Debug($"StopTracking: {service.FullName}");
      if (connection.State == HubConnectionState.Connected && service.IsTracking && !service.PendingRequest)
      {
        service.PendingRequest = true;
        await connection.InvokeAsync("StopTracking", service.FullName);
      }
    }

    private TrackerService? GetTracker(string fullName)
    {
      if (trackers.ContainsKey(fullName))
      {
        return trackers[fullName];
      }
      else
      {
        return null;
      }
    }

    private async Task GetTrackerServices()
    {
      if (connection.State == HubConnectionState.Connected)
      {
        await connection.InvokeAsync("GetTrackerServices");
      }
    }

    private TrackerService GetOrCreateTracker(string fullName, string? name = null)
    {
      if (trackers.ContainsKey(fullName))
      {
        var tracker = trackers[fullName];
        if (name != null)
        {
          tracker.Name = name;
        }
        return tracker;
      }
      else
      {
        var tracker = new TrackerService(fullName, name ?? fullName);
        trackers.Add(fullName, tracker);
        return tracker;
      }
    }

    private async void Dispose(bool disposing)
    {
      if (disposing)
      {
        if (connection != null)
        {
          if (connection.State == HubConnectionState.Connected)
          {
            await connection.StopAsync();
          }
          await connection.DisposeAsync();
        }
        KillServer();
      }
    }

    public void Dispose()
    {
      Dispose(true);
      GC.SuppressFinalize(this);
    }
  }
}
