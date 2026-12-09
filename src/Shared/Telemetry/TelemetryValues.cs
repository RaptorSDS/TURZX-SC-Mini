using TURZX.StarCitizen.Bridge.Telemetry;

namespace TURZX.StarCitizen.Bridge;

/// <summary>Flattens one telemetry frame into named values that display templates can use ({speed}, {shield}, …).</summary>
internal static class TelemetryValues
{
    // The game sends float.MaxValue when an altitude is not available.
    private const float NoValue = 1e30f;

    private static bool quantumSeen;

    public static Dictionary<string, object> From(TelemetryStreamResponse? frame, string state, string? lastEvent)
    {
        var v = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["state"] = state };
        if (lastEvent is not null) v["event"] = lastEvent;
        if (frame is null) return v;

        AddVehicle(v, frame.Vehicle?.State);
        AddWeapons(v, frame.Weapons);
        AddActor(v, frame.Actor);
        return v;
    }

    private static void AddVehicle(Dictionary<string, object> v, VehicleState? s)
    {
        if (s is null) return;
        v["ship"] = s.Name;
        v["ship_class"] = s.ClassName;
        v["maker"] = s.Manufacturer;
        v["vehicle_type"] = s.Type.ToString();
        v["lights"] = s.LightsEnabled;
        if (s.Health > 0) v["hull"] = (double)s.Health;
        if (s.Shields is { } shields) v["shield"] = (double)shields.Level;
        if (s.MasterMode is { } mode)
        {
            v["mode"] = mode.Mode switch
            {
                VehicleMasterMode.Navigation => "NAV",
                VehicleMasterMode.Scm => "SCM",
                VehicleMasterMode.Stealth => "STEALTH",
                _ => "-",
            };
            v["spooled"] = mode.Spooled;
        }
        if (s.Doors is { } doors)
        {
            v["doors"] = doors.OpenState.ToString().ToUpperInvariant();
            v["locked"] = doors.LockState == VehicleDoorState.Types.DoorLockState.Locked;
        }
        if (s.Annunciators is { } a)
        {
            v["warnings"] = Warnings(a, 3);
            v["warnings_major"] = Warnings(a, 5);
            v["warnings_minor"] = Warnings(a, 3, 4);
        }
        if (s.Power is { } p)
        {
            v["power"] = p.Powerplants;
            v["engines"] = p.Engines;
            v["weapons_power"] = p.Weapons;
            v["shields_power"] = p.ShieldGenerators;
        }

        if (s.Flight is not { } flight) return;
        if (flight.State is { } fs)
        {
            v["landed"] = fs.IsLanded;
            if (fs.HasGear) v["gear"] = Deployment(fs.Gear);
            if (fs.HasVtol) v["vtol"] = Deployment(fs.Vtol);
        }
        if (flight.Settings is { } set)
        {
            if (set.IfcsCoupled is { } c) v["coupled"] = c.Active;
            if (set.IfcsCruiseMode is { } cr) v["cruise"] = cr.Active;
            if (set.IfcsGSafe is { } g) v["gsafe"] = g.Active;
            if (set.IfcsEsp is { } e) v["esp"] = e.Active;
            if (set.IfcsSpeedLimiter is { } l) v["limiter"] = l.Active;
        }
        if (flight.Instruments is { } i)
        {
            v["speed"] = (double)i.Speed;
            v["h2"] = (double)i.HydrogenFuel;
            // 4.10 LIVE sends 0 for quantum fuel in some ships/states: only show it once a real value came in.
            if (i.QuantumFuel > 0) quantumSeen = true;
            if (quantumSeen) v["qt"] = (double)i.QuantumFuel;
            v["vsi"] = (double)i.VerticalSpeedIndicator;
            v["heading"] = (double)i.Heading;
            v["density"] = (double)i.AtmosphericDensity;
            if (i.Altitude < NoValue) v["alt"] = (double)i.Altitude;
            if (i.RadarAltitude < NoValue) v["radar_alt"] = (double)i.RadarAltitude;
            if (i.GMeter is { } gm) { v["g"] = (double)gm.Current; v["g_max"] = (double)gm.Max; }
            if (i.Boost is { } b) { v["boost"] = (double)b.Reserves; v["boosting"] = b.Engaged; }
        }
    }

    private static void AddWeapons(Dictionary<string, object> v, WeaponsFrame? w)
    {
        if (w is null) return;
        if (!string.IsNullOrEmpty(w.PresetName)) v["preset"] = w.PresetName;
        if (w.Weapons.Count > 0)
        {
            v["guns_ready"] = (long)w.Weapons.Count(x => x.ReadyToFire);
            v["guns"] = (long)w.Weapons.Count;
        }
        foreach (Countermeasures cm in w.Countermeasures)
        {
            if (cm.Type == Countermeasures.Types.CountermeasureType.Decoy) v["decoys"] = (long)cm.Amount;
            if (cm.Type == Countermeasures.Types.CountermeasureType.Noise) v["noise"] = (long)cm.Amount;
        }
    }

    private static void AddActor(Dictionary<string, object> v, ActorFrame? a)
    {
        if (a is null) return;
        if (a.Vitals is { } vit)
        {
            AddGauge(v, "hp", vit.Health);
            AddGauge(v, "o2", vit.Oxygen);
            AddGauge(v, "food", vit.Hunger);
            AddGauge(v, "water", vit.Thirst);
            if (vit.BodyTemperature is { } bt) v["body_temp"] = (double)bt.Current;
            v["heart"] = (double)vit.HeartRate;
            v["gravity"] = (double)vit.Gravity;
            v["pressure"] = (double)vit.Pressure;
            v["drunk"] = (long)vit.IntoxicationLevel;
        }
        if (a.State is { } st)
        {
            v["loco"] = st.Locomotion switch
            {
                ActorLocomotionState.OnFoot => "FOOT",
                ActorLocomotionState.Eva => "EVA",
                ActorLocomotionState.Seated => "SEAT",
                _ => "-",
            };
            v["role"] = st.CrewRole switch
            {
                ActorCrewRole.Pilot => "PILOT",
                ActorCrewRole.Gunner => "GUNNER",
                ActorCrewRole.Crew => "CREW",
                _ => "-",
            };
            if (!string.IsNullOrEmpty(st.SeatName)) v["seat"] = st.SeatName;
            v["uec"] = st.UecBalance;
        }
        if (a.Environment is { } env)
        {
            v["ext_temp"] = (double)env.ExternalTemperature;
            v["radiation"] = (double)env.AmbientRadiationRate;
            v["air"] = env.BreathableAtmosphere;
        }
    }

    private static void AddGauge(Dictionary<string, object> v, string name, Gauge? g)
    {
        if (g is null) return;
        v[name + "_raw"] = (double)g.Current;
        if (g.Max > 0) v[name] = (double)(g.Current / g.Max);
    }

    private static string Deployment(VehicleComponentDeploymentState s) => s switch
    {
        VehicleComponentDeploymentState.Retracted => "UP",
        VehicleComponentDeploymentState.Deployed => "DOWN",
        VehicleComponentDeploymentState.Deploying or VehicleComponentDeploymentState.Retracting => "MOVING",
        _ => "-",
    };

    /// <summary>
    /// Short names of the cockpit warning lights in the given state range, e.g. "QDRV SHLD".
    /// States: 3/4 = minor (amber, e.g. weapons locked in an armistice zone), 5/6 = major (red).
    /// </summary>
    private static string Warnings(VehicleAnnunciator a, int from, int to = 6)
    {
        var lights = new (string Name, VehicleAnnunciator.Types.AnnunciatorState State)[]
        {
            ("PWR", a.Pwr), ("WPN", a.Wpn), ("THR", a.Thr), ("SHLD", a.Shld), ("COOL", a.Cool),
            ("QDRV", a.Qdrv), ("RADR", a.Radr), ("PROX", a.Prox), ("HIT", a.Hit), ("MISL", a.Misl),
        };
        return string.Join(' ', lights.Where(l => (int)l.State >= from && (int)l.State <= to).Select(l => l.Name));
    }

    public static string EventName(GameEvent.Types.GameEventType type) => type switch
    {
        GameEvent.Types.GameEventType.ActorSpawn => "SPAWN",
        GameEvent.Types.GameEventType.ActorDead => "DEAD",
        GameEvent.Types.GameEventType.ActorEnterSeat => "ENTER SEAT",
        GameEvent.Types.GameEventType.ActorLeaveSeat => "LEAVE SEAT",
        GameEvent.Types.GameEventType.ActorRespawn => "RESPAWN",
        GameEvent.Types.GameEventType.ActorDowned => "DOWNED",
        _ => type.ToString().ToUpperInvariant(),
    };
}
