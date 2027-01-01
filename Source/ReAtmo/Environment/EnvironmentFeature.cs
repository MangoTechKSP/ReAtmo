using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;

namespace ReAtmo
{
    internal sealed class EnvironmentFeature : RenderFeature
    {
        public override string Id => "environment";
        BoolSetting wind, affectVessel,terrain,cloudClearance,terrainLift,mountainClouds,interaction,weather,snowCover,ripples,sound,waveForce;
        internal bool TerrainClearanceEnabled => cloudClearance.Value;
        readonly WeatherAudio audio=new WeatherAudio();
        ChoiceSetting mode,airflowPrecision,waterQuality,waterRange,waterResponse;
        readonly TerrainPatch patch=new TerrainPatch();
        readonly InlandIce inlandIce=new InlandIce();
        readonly Avalanche avalanche = new Avalanche();
        BoolSetting avalanches;
        readonly CloudWake wake=new CloudWake();
        readonly Aerodynamics flight=new Aerodynamics(), preview=new Aerodynamics();
        readonly SurfacePatch surface=new SurfacePatch();
        readonly EngineWind engines=new EngineWind();
        internal EngineWind ActiveEngines => engines;
        readonly FlightTrailHistory flightTrails = new FlightTrailHistory();
        readonly WingVortices wingClouds = new WingVortices();
        readonly AircraftCloudShadow aircraftShadow = new AircraftCloudShadow();
        readonly PlasmaHull plasmaHull = new PlasmaHull();
        BoolSetting trailSmoke, contrails, wingVapour, tipVortices;
        bool externalTips;
        bool DrawTips => tipVortices.Value && !externalTips;
        bool externalTrails, externalBlasts, externalAero, externalContrails, externalWake;
        bool DrawContrails => contrails.Value && !externalContrails;
        bool DrawShipFoam => shipFoam.Value && !externalWake;
        BoolSetting explosions,cloudShocks,blastRefraction;
        internal readonly BlastHistory Blasts = new BlastHistory();
        readonly StormField stormField=new StormField();
        CelestialBody stormOwner;
        BoolSetting glStormFeedback,cloudLightning,weatherEvents;
        readonly WheelWeather wheels=new WheelWeather();
        readonly WaterTrail waterTrail=new WaterTrail();
        readonly JetHeatHistory heatMarks = new JetHeatHistory();
        BoolSetting jetHeat,jetWind,optics,haze,basinFog,rainbow,moonBow,fogBow,evaporation,wetGrip,airWash,shipFoam,lens,tornadoes,reentryPlasma,bowShock;
        Vector4 tornado;
        int tornadoFrame = -1;
        double tornadoSampleTime = double.NaN;
        CelestialBody tornadoBody;
        double funnelGround;
#if DEBUG
        float nextAeroLog;
#endif
        CelestialBody owner;
        float vapour,particles,groundTemperature,groundHeightKm;
        Vector4 climate;
        double climateTime;
        CelestialBody climateBody;
        double strikeCycle=double.NaN;
        Vector3 strikePosition;
        float strikeStrength;
        double last;
        Vector2 swell,chop,travel,shortTravel;
        Vector3d lastPosition,lastWakePosition;
        double surfaceX,surfaceY;
        bool seaReady;
        readonly Vector4[] swellWave=new Vector4[WindSwell.Count];
        Vector3 waveEast,waveNorth;
        Vector2 craftOffset;
        Vessel floating;
        int waveFrame=-100;
        float gravity;
        sealed class ViewMotion
        {
            public Vector3 Anchor, Forward, Drift;
            public double DriftTime=double.NaN;
            public double Time=double.NaN;
            public float Water, Snow, Fly;
            public bool Under, Ready;
            public int ViewRevision;
        }
        readonly System.Collections.Generic.Dictionary<PlanetView,ViewMotion> motions=
            new System.Collections.Generic.Dictionary<PlanetView,ViewMotion>();
        // Two relaxation times let capillary waves respond promptly while
        // long wind waves retain momentum during lulls and direction changes.
        void Waves(PlanetView pv,Vector3 wind,Vector3 up,float dt)
        {
            Vector3 east=pv.WaterEast;
            Vector2 drive=new Vector2(Vector3.Dot(wind,east),Vector3.Dot(wind,Vector3.Cross(up,east)));
            if(!seaReady) { swell=chop=drive; travel=shortTravel=Vector2.zero; seaReady=true; }
            swell=Vector2.Lerp(swell,drive,1-Mathf.Exp(-dt/16));
            chop=Vector2.Lerp(chop,drive,1-Mathf.Exp(-dt/1.9f));
            travel+=swell*(0.59f*dt);
            shortTravel+=chop*(0.16f*dt);
            travel.x=Mathf.Repeat(travel.x,4096);travel.y=Mathf.Repeat(travel.y,4096);
            shortTravel.x=Mathf.Repeat(shortTravel.x,4096);shortTravel.y=Mathf.Repeat(shortTravel.y,4096);
            pv.SeaState=new Vector4(swell.x,swell.y,chop.x,chop.y);
            pv.WaveOffset=new Vector4(travel.x,travel.y,shortTravel.x,shortTravel.y);
        }
        bool simulating;
        int previousMode;
        public override void DeclareSettings(SettingsBuilder b)
        {
            wind=b.Bool("wind",true);
            glStormFeedback=b.Bool("glStormFeedback",false);
            jetWind=b.Bool("jetWind",true);
            jetHeat=b.Bool("jetHeat",true);
            optics=b.Bool("optics",true);
            haze=b.Bool("haze",true);
            basinFog=b.Bool("basinFog",true);
            rainbow=b.Bool("rainbow",true);
            moonBow=b.Bool("moonBow",true);
            fogBow=b.Bool("fogBow",true);
            evaporation=b.Bool("evaporation",true);
            wetGrip=b.Bool("wetGrip",false);
            airWash=b.Bool("airWash",true);
            shipFoam=b.Bool("shipFoam",true);
            affectVessel=b.Bool("affectVessel",false);
            mode=b.Choice("aeroMode",new[]{"opt_aero_low","opt_aero_grid","opt_aero_fluid"},0);
            airflowPrecision=b.Choice("airflowPrecision",new[]{"24 × 12 × 18","32 × 16 × 24","44 × 22 × 33"},1);
            terrain=b.Bool("terrain",true);
            cloudClearance=b.Bool("cloudClearance",true);
            terrainLift=b.Bool("terrainLift",true);
            mountainClouds=b.Bool("mountainClouds",true);
            interaction=b.Bool("interaction",true);
            weather=b.Bool("weather",false);
            weatherEvents=b.Bool("weatherEvents",true);
            cloudLightning=b.Bool("cloudLightning",true);
            tornadoes=b.Bool("tornadoes",true);
            explosions=b.Bool("explosions",true);
            cloudShocks=b.Bool("cloudShocks",true);
            blastRefraction=b.Bool("blastRefraction",true);
            reentryPlasma=b.Bool("reentryPlasma",true);
            bowShock=b.Bool("bowShock",true);
            trailSmoke=b.Bool("trailSmoke",true);
            contrails=b.Bool("contrails",true);
            wingVapour=b.Bool("wingVapour",true);
            tipVortices=b.Bool("tipVortices",true);
            snowCover=b.Bool("snowCover",true);
            avalanches=b.Bool("avalanches",true);
            lens=b.Bool("lens",true);
            sound=b.Bool("sound",true);
            if(!SettingsStore.Has("environment.waterQuality"))
            {
                int legacy=SettingsStore.GetInt("environment.waterPrecision",-1);
                if(legacy>=0 && legacy<=2) SettingsStore.SetInt("environment.waterQuality",legacy==0 ? 0 : 1);
            }
            waterQuality=b.Choice("waterQuality",new[]{"opt_water_high","opt_water_higher","opt_water_ultra",
                "opt_water_very_high","opt_water_extreme"},3);
            waterRange=b.Choice("waterRange",new[]{"opt_water_wide","opt_water_wider","opt_water_widest"},0);
            waterResponse=b.Choice("waterResponse",new[]{"opt_water_subtle","opt_water_realistic","opt_water_strong"},1);
            ripples=b.Bool("ripples",true);
            waveForce=b.Bool("waveForce",false);
        }

        public void ClosePanel() { preview.Clear(); }
        public void Panel() { if(IsRunning && !externalAero) preview.Panel(mode.Value,airflowPrecision.Value,flight); else preview.Clear(); }
        public void ReleaseFlight()
        {
            if(!simulating) return;
            flight.Clear();
            simulating=false;
        }
#if DEBUG
        public string AirStatus => externalAero ? "FAR" : "mode="+mode.Value+" wind="+(wind.Value && affectVessel.Value)+" jets="+engines.Count+" "+flight.Status;
#endif
        public override void Render(RenderContext rc) {}
        public override void Destroy()
        {
            wake.Clear(); audio.Clear(); flight.Clear(); preview.Clear(); patch.Clear(); surface.Clear();
            inlandIce.Clear();
            engines.Clear(); flightTrails.Clear(); stormField.Clear(); wheels.Clear(); waterTrail.Clear();
            wingClouds.Clear();
            aircraftShadow.Clear();
            Blasts.Sync(false);
            avalanche.Clear();
            plasmaHull.Clear();
            heatMarks.Clear();
            owner=climateBody=stormOwner=null; floating=null; seaReady=false; simulating=false; vapour=particles=0;
            motions.Clear();
            tornadoBody=null; tornadoFrame=-1; tornadoSampleTime=double.NaN;
            funnelLayer=null;
#if DEBUG
            nextAeroLog=0;
#endif
            strikeCycle=double.NaN;
        }

        public void Sync(bool active, bool lensEngines)
        {
            bool run=active && IsRunning;
            WindField.Enabled=run && wind.Value;
            // A map or camera switch suspends drawing, not the flight or its event stream.
            Blasts.Sync(run && explosions.Value && !externalBlasts && HighLogic.LoadedSceneIsFlight &&
                FlightGlobals.ready);
            if(!run || !FlightGlobals.ready)
            {
                if (!active || !lensEngines || !FlightGlobals.ready) engines.Clear();
                wake.Clear();
                flightTrails.Clear();
            }
            else flightTrails.Retain(trailSmoke.Value && !externalTrails, DrawContrails);
            if (!run || !FlightGlobals.ready || (!wingVapour.Value && !DrawTips)) wingClouds.Clear();
            if (!run || !FlightGlobals.ready || !weather.Value || !jetHeat.Value) heatMarks.Clear();
            if(!run || !weather.Value) { stormField.Clear(); stormOwner=null; }
            else if(!snowCover.Value) stormField.ReleaseSnow();
            UpdateStormFeedback(run && weather.Value);
            if (!run || !weather.Value || !snowCover.Value || !avalanches.Value || !FlightGlobals.ready)
                avalanche.Clear();
            if(!run) wheels.Clear();
            else if(!wetGrip.Value || !weather.Value || !ReAtmoScene.LocalPassActive) wheels.ReleaseGrip();
            if(!run || previousMode!=mode.Value || !FlightGlobals.ready) ReleaseFlight();
            if(!run || (!terrain.Value && !cloudClearance.Value && !(haze.Value && basinFog.Value) && owner?.ocean!=true && !(weather.Value && snowCover.Value))) patch.Clear();
            // A paused map round trip must not reset drift, FFT foam or the
            // local solver. Retain only this flight's still-live water state.
            bool local=ReAtmoScene.LocalPassActive;
            if(!run || !local) inlandIce.Clear();
            double age=!local && run && seaReady && HighLogic.LoadedSceneIsFlight && FlightGlobals.ready &&
                floating!=null && floating==FlightGlobals.ActiveVessel && owner==FlightGlobals.currentMainBody
                ? Planetarium.GetUniversalTime()-last : double.PositiveInfinity;
            bool hold=age>=0 && age<12; // longest WaterTrail packet lifetime
            if(!run || !ripples.Value || (!local && (!hold || age>=0.25))) surface.Clear();
            audio.Trim(run && local && weather.Value && sound.Value);
            if(!run || (!local && !hold))
            {
                if(seaReady) PlanetPasses.ReleaseWater();
                seaReady=false;
                waterTrail.Clear();
            }
            else waterTrail.Retain(airWash.Value,DrawShipFoam);
            if(!run) preview.Clear();
        }

        void UpdateStormFeedback(bool active)
        {
            if (!active || !glStormFeedback.Value || !PlatformCaps.IsOpenGL || !ReAtmoScene.LocalPassActive)
            {
                stormField.UpdateSynchronousReadback(false, 0);
                return;
            }

            CelestialBody body = FlightGlobals.currentMainBody;
            if (stormOwner != body) stormField.Clear();
            bool nearWeather = body != null && stormOwner == body &&
                body.GetAltitude(ReAtmoScene.LocalCamera.transform.position) < 12000;
            stormField.UpdateSynchronousReadback(nearWeather, nearWeather ? Planetarium.GetUniversalTime() : 0);
        }

        internal static Vector3 LocalWind(PlanetAssets assets, Matrix4x4 frame, Vector3 up, double time,
            float height, float agl, bool overWater)
        {
            if (assets == null || !WindField.Enabled) return Vector3.zero;
            FlatCloudLayer preferred = null;
            foreach (var layer in assets.MenuLayers)
            {
                if (layer.AnnualWeather && !layer.Cirrus)
                {
                    float equivalent = assets.RadiusM > 0 ? (float)(6371000.0 / assets.RadiusM) : 1f;
                    Vector3 position = frame.transpose.MultiplyVector(up);
                    return frame.MultiplyVector(EarthWeather.Sample(position,layer.ForecastTime(time),height*equivalent,agl*equivalent,overWater));
                }
                if (preferred == null && !layer.Cirrus) preferred = layer;
            }

            float reference = preferred == null ? (float)assets.AtmosphereHeightM * 0.035f : preferred.AltitudeKm*1000;
            float mean = preferred == null ? 3.5f : preferred.WindSpeed;
            return WindField.Sample(frame.MultiplyVector(Vector3.up),frame.MultiplyVector(Vector3.forward),
                up,time,mean,reference,height,agl,overWater);
        }

        internal void UpdateEngines(Vessel craft, bool needed, bool includeNearby)
        {
            if (needed && craft != null && !craft.packed && craft.loaded && !craft.isEVA && craft.ReferenceTransform != null)
                engines.Update(craft, includeNearby);
            else if (engines.Owner != null) engines.Clear();
        }

        public void Physics(Vessel craft, bool lensEngines)
        {
            if(wetGrip.Value && weather.Value && ReAtmoScene.LocalPassActive && craft!=null &&
                craft.Landed && !craft.packed && craft.loaded && !craft.isEVA && stormOwner == craft.mainBody)
            {
                stormField.AdvanceTime(Planetarium.GetUniversalTime(), Time.realtimeSinceStartup);
                wheels.Grip(craft,stormField);
            }
            else wheels.ReleaseGrip();
            bool jets=WindField.Enabled && jetWind.Value;
            bool jetLoads=!externalAero && mode.Value!=0 && affectVessel.Value;
            bool jetVisuals=weather.Value || (ripples.Value && craft?.mainBody?.ocean==true);
            bool smoke = trailSmoke.Value && !externalTrails;
            bool sharedJets = interaction.Value || (jets && (jetLoads || jetVisuals));
            bool heat = jetHeat.Value && weather.Value && craft != null && craft.altitude - craft.terrainAltitude < 245;
            UpdateEngines(craft, lensEngines || sharedJets || smoke || DrawContrails || heat, sharedJets);
            if (heat && engines.Count > 0) heatMarks.Record(craft, engines, Planetarium.GetUniversalTime());
            bool sampleTrails = (smoke || DrawContrails) && (engines.Count > 0 || flightTrails.HasOwner)
                && craft?.mainBody?.atmosphere == true;
            bool wings = wingVapour.Value || DrawTips;
            double trailTime = (sampleTrails || wings) ? Planetarium.GetUniversalTime() : 0;
            Vector3? trailWind = null;
            // Advance the existing sample cadence even when the active ports leave no trail.
            bool exhaust = sampleTrails && flightTrails.NeedsSample(craft, trailTime)
                && engines.HasTrailSource(smoke, DrawContrails);
            bool sampleWings = wings && wingClouds.NeedsSample(craft, trailTime);
            if (exhaust || sampleWings)
            {
                var b = craft.mainBody;
                Quaternion rotation = b.scaledBody != null ? b.scaledBody.transform.rotation : b.transform.rotation;
                var local = Quaternion.Inverse(rotation) * (Vector3)craft.upAxis;
                Vector3 drift = VesselWind(craft, rotation, trailTime);
                trailWind = drift;
                float front = Mathf.Sin(local.x * 16.2f + local.z * 6.1f + (float)(trailTime % 64800) * 0.0000969627f);
                float wave = Mathf.Sin(local.z * 11.9f - local.y * 19.6f + local.x * 4.2f);
                float jetBand = Mathf.Exp(-12 * Mathf.Pow(Mathf.Abs(local.y) - 0.62f, 2));
                float humidity = Mathf.Clamp(0.71f + 0.16f * front + 0.12f * wave + 0.17f * jetBand, 0.18f, 1.26f);
                if (exhaust) flightTrails.Record(craft, engines, rotation, drift, humidity, trailTime, smoke, DrawContrails);
                if (sampleWings) wingClouds.Record(rotation, drift, humidity, trailTime, wingVapour.Value, DrawTips);
            }
            if(waveForce.Value && seaReady && ReAtmoScene.LocalPassActive && Time.frameCount-waveFrame<=1 &&
               craft!=null && craft==floating && craft.Splashed && !craft.packed && craft.loaded &&
               !craft.isEVA && TimeWarp.CurrentRate<=1.01f)
            {
                Vector3 up=craft.upAxis;
                Vector3 center=craft.GetWorldPos3D();
                int count=craft.parts.Count;
                // Only incident swell acts on wet rigidbodies. Feeding the
                // hull's own pressure back into buoyancy can drive oscillation.
                float limit=Mathf.Min(0.7f,gravity*0.12f);
                for(int j=0;j<count && j<64;j++)
                {
                    Part part=craft.parts[j];
                    if(part==null || part.submergedPortion<=0) continue;
                    Rigidbody rb=part.Rigidbody;
                    if(rb==null || rb.isKinematic) continue;
                    Vector3 rel=rb.worldCenterOfMass-center;
                    Vector2 at=craftOffset+new Vector2(Vector3.Dot(rel,waveEast),Vector3.Dot(rel,waveNorth));
                    float vertical=WindSwell.VerticalAcceleration(swellWave,at,gravity);
                    if(!float.IsNaN(vertical)) rb.AddForce(up*(Mathf.Clamp(vertical,-limit,limit)*Mathf.Clamp01((float)part.submergedPortion*4)),ForceMode.Acceleration);
                }
            }
            // FAR owns the vessel loads. Keep weather, wakes and ocean forces above independent.
            if(externalAero) { ReleaseFlight(); return; }
            bool stockWind = mode.Value==0 && WindField.Enabled && affectVessel.Value;
            if((mode.Value==0 && !stockWind) || craft==null || craft.packed || !craft.loaded || craft.atmDensity<0.0001 || craft.isEVA)
            {
                ReleaseFlight();
                return;
            }
            if(previousMode!=mode.Value) ReleaseFlight();
            Vector3 air=Vector3.zero;
            if(WindField.Enabled && affectVessel.Value)
            {
                // The trail and the loads use the same craft wind in this physics tick.
                if (trailWind.HasValue) air = trailWind.Value;
                else
                {
                    var b = craft.mainBody;
                    Quaternion rotation = b.scaledBody != null ? b.scaledBody.transform.rotation : b.transform.rotation;
                    air = VesselWind(craft, rotation, sampleTrails ? trailTime : Planetarium.GetUniversalTime());
                }
            }
            simulating=true; previousMode=mode.Value;
            flight.FixedStep(craft,air,mode.Value,airflowPrecision.Value,jets && jetLoads && engines.Count>0 ? engines : null);
#if DEBUG
            if(Time.unscaledTime>=nextAeroLog)
            {
                nextAeroLog=Time.unscaledTime+12;
                Log.Info("aero "+AirStatus);
            }
#endif
        }

        static Vector3 VesselWind(Vessel craft, Quaternion rotation, double time)
        {
            if (!WindField.Enabled) return Vector3.zero;
            var body = craft.mainBody;
            var assets = PlanetAssetCache.Get(body.bodyName, body.Radius, body.atmosphereDepth);
            return LocalWind(assets, Matrix4x4.Rotate(rotation), craft.upAxis, time,
                (float)craft.altitude, (float)craft.radarAltitude, body.ocean && craft.terrainAltitude <= 0);
        }

        Vector4 VesselWaterWake(PlanetView view, Vessel craft, Vector3 ambientWind)
        {
            if(craft==null || craft.terrainAltitude>0.25) return Vector4.zero;
            float altitude=(float)craft.altitude;
            bool ship=craft.Splashed;
            if(ship ? !DrawShipFoam : !airWash.Value || craft.Landed || altitude>=60 || altitude<0) return Vector4.zero;
            Vector3 up=craft.upAxis;
            Vector3 speedOnGround=Vector3.ProjectOnPlane((Vector3)craft.srf_velocity,up);
            float speed=speedOnGround.magnitude;
            if(speed<(ship ? 0.7f : 15)) return Vector4.zero;
            Vector3 direction=speedOnGround/speed;
            float width=Mathf.Clamp(craft.vesselSize.magnitude*(ship ? 0.23f : 0.20f),2.7f,13.5f);
            Vector3d position=craft.GetWorldPos3D()-craft.mainBody.position;
            Vector3 shift;
            float strength;
            if(ship)
            {
                shift=-direction*Mathf.Clamp(width*0.86f,2,13);
                // Small displacement craft already throw a visible wake at
                // walking speed. Saturate instead of scaling with speed².
                strength=1-Mathf.Exp(-0.18f*(speed-0.7f));
            }
            else
            {
                float airspeed=(speedOnGround-ambientWind).magnitude;
                float atmos=Mathf.Sqrt(Mathf.Clamp01((float)craft.atmDensity));
                strength=Mathf.InverseLerp(15,70,airspeed)*atmos*(1-Mathf.SmoothStep(0,1,altitude/60));
                shift=(ambientWind*0.35f-direction*2.2f)*(altitude/(3.8f+0.075f*airspeed));
                width+=altitude*0.18f;
            }
            if(strength<0.006f) return Vector4.zero;
            QuaternionD worldToBody=QuaternionD.Inverse(craft.mainBody.scaledBody!=null
                ? craft.mainBody.scaledBody.transform.rotation : craft.mainBody.transform.rotation);
            Vector3d onWater=(position+(Vector3d)shift).normalized*craft.mainBody.Radius;
            Vector3d point=worldToBody*onWater;
            waterTrail.Emit(point.x,point.y,point.z,view.WorldToBody.MultiplyVector(direction),
                view.Time,width,speed,strength*ShallowWater.ResponseGain(waterResponse.Value),ship,
                view.WorldToBody.MultiplyVector(ambientWind)*0.035f,
                Mathf.Max(0.1f,(float)(craft.mainBody.gravParameter/(craft.mainBody.Radius*craft.mainBody.Radius))));
            // The trail starts aft; the pressure source rides at the bow.
            if(ship) shift=direction*Mathf.Min(width*0.92f,9);
            Vector3 east=view.WaterEast;
            return new Vector4(Vector3.Dot(east,shift),Vector3.Dot(Vector3.Cross(up,east),shift),width,strength);
        }

        string weatherKey;
        int weatherFrame=-100;
        internal string CurrentWeather => weather.Value && weatherEvents.Value && IsRunning &&
            Time.frameCount-weatherFrame<=1 ? weatherKey : null;

        void PopulateEvents(PlanetView view, Vector4 column, bool ocean, Vector3 air, Vector3 up)
        {
            float terrain=view.SnowSurface.w;
            float temperature=view.GroundKelvin;
            float speed=view.Moisture;
            float humidity=Mathf.Clamp01(climate.w+0.15f*vapour);
            float dry=WeatherEvents.DryAir(humidity,column.y,ocean);
            bool readable=stormField.Recent(view.StormLayer,view.Time,Time.realtimeSinceStartup,
                view.WorldToBody.MultiplyVector(view.CameraPosKm));
            view.WeatherEvents=new Vector4(1,temperature,terrain,dry);
            view.Suspension=WeatherEvents.Suspension(column,temperature,speed,
                Vector3.Dot(up,view.SunDir),humidity,ocean,snowCover.Value,readable);
            var motion=MotionOf(view);
            double dt=view.Time-motion.DriftTime;
            if (!(dt>=0 && dt<60)) motion.Drift=Vector3.zero;
            else if (dt>0)
                motion.Drift=WrapAnchor((Vector3d)motion.Drift+
                    (Vector3d)view.WorldToBody.MultiplyVector(air)*(dt*0.76));
            motion.DriftTime=view.Time;
            view.WeatherAdvection=motion.Drift;
            weatherKey=WeatherEvents.Describe(column,view.Suspension,temperature,speed,dry);
            weatherFrame=Time.frameCount;
        }

        void LocalWeather(PlanetView view, Vector3 up,Vector4 column,float altitude,float clock,
            bool ocean, FlatCloudLayer layer)
        {
            float snow=view.FreezeFraction;
            float ceiling=view.PrecipitationCeilingKm;
            float falling=column.x*(1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(ceiling-0.1f,ceiling+0.25f,altitude)));
            // Ten opportunities per minute. Use distinct draws for the
            // location, timing and probability of a discharge.
            double cycle=System.Math.Floor(view.Time/6);
            float seed=StrikeDraw(cycle,0);
            float age=(float)(view.Time-cycle*6)-StrikeDraw(cycle,1)*4.8f;
            Vector3 east=view.WaterEast, north=Vector3.Cross(up,east);
            if(cycle!=strikeCycle)
            {
                strikeCycle=cycle;
                strikeStrength=0;
                for(int i=0;i<12;i++)
                {
                    float angle=6.2831853f*seed+i*2.39996f;
                    float distance=1.15f+(i%4)*1.85f;
                    Vector3 offset=distance*(east*Mathf.Sin(angle)+north*Mathf.Cos(angle));
                    Vector3 candidate=view.WorldToBody.MultiplyVector(view.CameraPosKm+offset);
                    float amount=stormField.Sample(candidate).x*(1-snow);
                    if(amount>strikeStrength)
                    {
                        strikeStrength=amount;
                        strikePosition=candidate.normalized*view.RadiusKm;
                    }
                }
                bool eyewall = strikeStrength > 0.55f && layer.AnnualWeather &&
                    EarthWeather.InCycloneCore(layer.ForecastTime(view.Time),strikePosition.normalized);
                if(!HasStrike(cycle,strikeStrength,ocean,eyewall)) strikeStrength=0;
            }
            Vector3 target=view.WorldToBody.transpose.MultiplyVector(strikePosition)-view.CameraPosKm;
            Vector2 plane=new Vector2(Vector3.Dot(target,east),Vector3.Dot(target,north));
            float range=Mathf.Max(0.12f,plane.magnitude);
            float flash=strikeStrength>0 && age>=0 && age<1
                ? Mathf.Exp(-age*10f)+0.48f*Mathf.Exp(-Mathf.Abs(age-0.19f)*31f) : 0;
            view.Strike=new Vector4(plane.x/range,plane.y/range,range,seed);
            view.Weather=new Vector4(falling*(1-snow),falling*snow,flash,clock);
            if(view.CloudLightning && flash>0)
            {
                Vector3 n=strikePosition.normalized;
                view.CloudStroke=new Vector4(n.x,n.y,n.z,flash*strikeStrength);
            }
            if(sound.Value) audio.Tick(view.Weather.x,cycle,age,range,strikeStrength,view.Time);
        }

        internal static bool HasStrike(double slot, float liquid, bool ocean, bool eyewall)
        {
            // Calibrate per local active cell, not per rain sample. There are
            // ten independent opportunities a minute, including quiet slots.
            float core=Mathf.InverseLerp(0.55f,1,liquid);
            float perMinute=eyewall ? 0.16f : ocean ? 0.8f : 2.2f;
            return core>0 && StrikeDraw(slot,2)<0.1f*perMinute*core*core;
        }

        static float StrikeDraw(double slot, int draw)
        {
            unchecked
            {
                uint bits=(uint)(long)slot*3u+(uint)draw+1u;
                bits^=bits>>16;
                bits*=0x7feb352du;
                bits^=bits>>15;
                bits*=0x846ca68bu;
                return ((bits^(bits>>16))>>8)*(1f/16777216f);
            }
        }

        float radiationFog, liquidFog;
        void PopulateOptics(PlanetView view,CelestialBody body,Vessel craft,Vector3 camera,
            Vector3 up,Vector3 air,float altitude,Vector4 column)
        {
            view.MoonBow = moonBow.Value && view.ReflectedLight.w > 0.002f;
            if(!optics.Value && !haze.Value && !rainbow.Value && !evaporation.Value && !weather.Value) return;
            float sun=Mathf.SmoothStep(0,1,Mathf.InverseLerp(-0.04f,0.64f,Vector3.Dot(up,view.SunDir)));
            if(climateBody!=body || view.Time<climateTime || view.Time-climateTime>0.9)
            {
                bool reset=climateBody!=body || view.Time<climateTime;
                float dt=reset ? 0 : Mathf.Min(60,(float)(view.Time-climateTime));
                climateBody=body;
                climateTime=view.Time;
                if(reset) vapour=particles=0;
                bool craftNearby=craft!=null && (craft.GetWorldPos3D()-(Vector3d)camera).sqrMagnitude<9000000;
                double ground=craftNearby ? craft.terrainAltitude : body.pqsController!=null && altitude<=32
                    ? body.TerrainAltitude(body.GetLatitude(camera),body.GetLongitude(camera),true) : 0;
                float land=body.ocean && ground<=0 ? 0 : 1;
                groundHeightKm=Mathf.Max(0,(float)ground*0.001f);
                float temp=(float)BodyRegistry.Temperature(body, (Vector3d)camera);
                liquidFog = body.ocean && body.atmosphereContainsOxygen
                    ? Mathf.SmoothStep(0,1,Mathf.InverseLerp(253f,273f,temp)) : 0;
                groundTemperature=(float)BodyRegistry.Temperature(body, body.position+(Vector3d)up*(body.Radius+System.Math.Max(0,ground)));
                float wind=air.magnitude;
                float amount=Mathf.Max(column.x,column.w*0.6f);
                climate=BoundaryAir.Climate(temp,groundTemperature+2*sun,wind,amount,land,sun,vapour,particles,out float flux);
                float dust=land*sun*(1-column.y)*Mathf.SmoothStep(0,1,Mathf.InverseLerp(5,17,wind));
                float sink=0.006f+0.055f*column.x+wind*0.0008f;
                vapour=Mathf.Clamp01(vapour+dt*((evaporation.Value ? flux : 0)*0.032f-vapour*sink));
                particles=Mathf.Clamp01(particles+dt*(dust*0.026f+(1-land)*wind*0.0006f-particles*sink));
                climate.y*=land>0 ? 0.56f : 1;
                radiationFog = body.bodyName=="Kerbin" || body.bodyName=="Earth"
                    ? BoundaryAir.RadiationFog(groundTemperature,wind,amount,Vector3.Dot(up,view.SunDir),land,vapour) : 0;
            }
            view.RadiationFog=haze.Value ? radiationFog : 0;
            view.FogBow = fogBow.Value && haze.Value ? liquidFog : 0;
            view.AirOptics=new Vector4(optics.Value ? climate.x*0.033f : 0,
                haze.Value ? climate.y*(evaporation.Value ? 1 : 0.62f) : 0,haze.Value ? 0.085f+climate.z : 0,
                rainbow.Value ? 1 : 0);
            view.AirOpticsClimate=new Vector4((float)(view.Time%4096),Mathf.Max(0,altitude),
                evaporation.Value ? vapour : 0,optics.Value ? 1 : 0);
        }

        bool externalPlasma;
        public override void Create()
        {
            externalContrails = Compat.ConflictDetector.Has("Contrails");
            externalTips = Compat.ConflictDetector.Has("WingtipVortex");
            externalWake = Compat.ConflictDetector.Has("WakeSplashEffects");
            externalAero = Compat.ConflictDetector.Has("FAR");
            externalBlasts = Compat.ConflictDetector.Has("ProceduralPyrotechnics") || Compat.ConflictDetector.Has("VolumetricExplosionFX");
            externalPlasma = Compat.ConflictDetector.Has("Firefly") || Compat.ConflictDetector.Has("Emberwake");
            externalTrails = Compat.ConflictDetector.Has("RaymarchedPlumeTrails") || Compat.ConflictDetector.Has("VolumetricSmoke");
        }

        static float HottestExposedSkin(Vessel craft)
        {
            double hottest = 0;
            var parts = craft.parts;
            for (int i = 0; i < parts.Count; ++i)
            {
                Part part = parts[i];
                if (part == null || part.ShieldedFromAirstream) continue;
                double kelvin = part.skinTemperature;
                if (kelvin > hottest && !double.IsInfinity(kelvin)) hottest = kelvin;
            }
            return (float)hottest;
        }

        void PopulatePlasma(PlanetView view, Vessel craft, Vector3 camera, PlanetAssets assets, Matrix4x4 bodyToWorld,
            ref Vector3? vesselAir)
        {
            if (craft == null || craft.isEVA || craft.ReferenceTransform == null) return;
            var entry = EntryControls.Current;
            bool plasma = reentryPlasma.Value && !externalPlasma && entry.Enabled && entry.Intensity > 0 &&
                (entry.Glow || entry.Bow || entry.Plasma || entry.Fill || entry.Sparks);
#if DEBUG
            bool preview = plasma && EntryControls.Preview;
#else
            const bool preview = false;
#endif
            float density = (float)craft.atmDensity;
            bool inAir = density > 0 && !float.IsInfinity(density);
            if ((!plasma && !bowShock.Value) || (!inAir && !preview)) return;
            Vector3 at = (Vector3)((craft.GetWorldPos3D() - (Vector3d)camera) * 0.001);
            if (at.sqrMagnitude > 1.35f * 1.35f) return;

            // Only measured motion can drive refraction or feed the cloud wake.
            // A preview in orbit must not request a fictitious local wind.
            Vector3 upstream = Vector3.zero;
            float speed = 0, mach = 0, strength = 0, pressurePa = 0;
            if (inAir)
            {
                Vector3 air = LocalWind(assets, bodyToWorld, craft.upAxis, view.Time,
                    (float)craft.altitude, (float)craft.radarAltitude, craft.mainBody.ocean && craft.terrainAltitude <= 0);
                vesselAir = air;
                Vector3 velocity = (Vector3)craft.srf_velocity - air;
                speed = velocity.magnitude;
                float sound = (float)craft.speedOfSound;
                if (speed > 0 && sound > 0 && !float.IsInfinity(speed) && !float.IsInfinity(speed / sound))
                {
                    mach = speed / sound;
                    upstream = velocity / speed;
                    if (bowShock.Value) strength = BowShockPass.Strength(mach, speed, density, out pressurePa);
                }
            }
            float ambient = (float)craft.atmosphericTemperature;
            float gamma = (float)craft.mainBody.atmosphereAdiabaticIndex;
            float threshold = entry.Threshold;
            // A minimum nose radius bounds the heat before a costly hull fit.
            bool moving = plasma && mach > 0;
            if (!preview && strength <= 0 && (!moving ||
                !(PlanetPasses.EntryHeat(speed, mach, density, 0.65f, ambient, gamma, threshold) > 0))) return;
            var radius = 0.5f * craft.vesselSize;
            bool fitted = plasmaHull.TryFit(craft, out Vector3 hullCenter, out Vector3 hullRadius,
                entry.Geometry && (preview || moving));
            if (fitted)
            {
                at = (hullCenter - camera) * 0.001f;
                radius = hullRadius;
            }
            radius.x = Mathf.Clamp(radius.x, 0.65f, 62f);
            radius.y = Mathf.Clamp(radius.y, 0.65f, 62f);
            radius.z = Mathf.Clamp(radius.z, 0.65f, 62f);
            Matrix4x4 frame = Matrix4x4.Rotate(Quaternion.Inverse(craft.ReferenceTransform.rotation));
            float heat = moving ? PlanetPasses.EntryHeat(speed, mach, density,
                Mathf.Min(radius.x, Mathf.Min(radius.y, radius.z)), ambient, gamma, threshold) : 0;
            view.PlasmaActualHeat = heat;
            view.PlasmaPreview = preview;
            if (bowShock.Value && mach > 1)
            {
                if (heat > 0)
                    strength = Mathf.Max(strength, heat * Mathf.SmoothStep(0, 1,
                        Mathf.InverseLerp(0.000001f, 0.00007f, density)));
                if (strength > 0) BowShockPass.Fit(view, at, radius * 0.001f, frame, upstream, mach, strength, pressurePa);
            }

#if DEBUG
            // Override visual inputs only after all real shock data is final.
            if (preview)
            {
                heat = Mathf.Clamp01(entry.Heat);
                upstream = EntryControls.PreviewWind(craft).normalized;
                if (upstream.sqrMagnitude < 0.5f) upstream = craft.ReferenceTransform.up;
                mach = Mathf.Lerp(2f, 24f, heat);
            }
#endif
            if (!(heat > 0)) return;
            view.Entry = entry;
            // Ignore hot cargo in closed bays. Preview changes visual input only.
#if DEBUG
            view.PlasmaSkinK = preview ? Mathf.Lerp(300f, 3000f, heat) : HottestExposedSkin(craft);
#else
            view.PlasmaSkinK = HottestExposedSkin(craft);
#endif
            view.PlasmaProfileCount = 0;
            view.PlasmaSurfaces = fitted && entry.Geometry ? plasmaHull.Surfaces : null;
            if (fitted && entry.Geometry)
                view.PlasmaProfileCount = plasmaHull.Profile(upstream, view.PlasmaProfile, entry.Wings,
                    out view.PlasmaArea, out view.PlasmaBluntness);
            view.PlasmaCenter = new Vector4(at.x, at.y, at.z, heat);
            view.PlasmaWind = upstream;
            view.PlasmaWind.w = mach;
            view.PlasmaBounds = radius * 0.001f;
            view.PlasmaFrame = frame;
        }

        static float WrapMetres(double metres)
        {
            double wrapped=metres%4096.0;
            if(wrapped<0) wrapped+=4096.0;
            return (float)wrapped;
        }
        static Vector3 WrapAnchor(Vector3d bodyPos)
        {
            return new Vector3(WrapMetres(bodyPos.x),WrapMetres(bodyPos.y),WrapMetres(bodyPos.z));
        }
        static Vector3 UnwrapDelta(Vector3 now,Vector3 previous)
        {
            Vector3 d=now-previous;
            if(d.x>2048) d.x-=4096; else if(d.x<-2048) d.x+=4096;
            if(d.y>2048) d.y-=4096; else if(d.y<-2048) d.y+=4096;
            if(d.z>2048) d.z-=4096; else if(d.z<-2048) d.z+=4096;
            return d;
        }
        ViewMotion MotionOf(PlanetView pv)
        {
            ViewMotion state;
            if(!motions.TryGetValue(pv,out state)) motions[pv]=state=new ViewMotion();
            return state;
        }
        void AnchorCamera(PlanetView pv,CelestialBody body,Vector3 camera)
        {
            Vector3d bodyPos=QuaternionD.Inverse(body.scaledBody!=null ? body.scaledBody.transform.rotation : body.transform.rotation)*
                ((Vector3d)camera-body.position);
            Vector3 wrapped=WrapAnchor(bodyPos);
            ViewMotion state=MotionOf(pv);
            Vector3 velocity=Vector3.zero;
            // A cut between seats can move the eye several metres in one
            // frame. Keep the planet-fixed lattice, but never turn that jump
            // into an airspeed or carry a wet exterior lens into the cabin.
            if (state.ViewRevision != ReAtmoScene.View.Revision)
            {
                state.ViewRevision = ReAtmoScene.View.Revision;
                state.Ready = state.Under = false;
                state.Water = state.Snow = state.Fly = 0;
                state.Forward = Vector3.zero;
            }
            if(state.Ready && pv.Time>=state.Time)
            {
                float dt=(float)(pv.Time-state.Time);
                Vector3 delta=UnwrapDelta(wrapped,state.Anchor);
                // A floating-origin jump is not flight. Keep the lattice still
                // for that frame instead of inventing a crawl.
                if(dt>1e-4f && dt<2.5f && delta.sqrMagnitude<1400f*1400f) velocity=delta/dt;
            }
            state.Anchor=wrapped;
            state.Time=pv.Time;
            state.Ready=true;
            pv.SurfaceAnchor=new Vector4(wrapped.x,wrapped.y,wrapped.z,ReAtmoScene.View.DropClearance);
            pv.CamMotion=new Vector4(velocity.x,velocity.y,velocity.z,velocity.magnitude);
        }
        void UpdateLens(PlanetView pv,Camera cam,float rain,float snow,bool underwater)
        {
            // PopulateEnvironment already cleared Lens. World precipitation,
            // ground wetness and cloud lighting are independent of this pass.
            if (ReAtmoScene.View.InCabin) return;
            ViewMotion state=MotionOf(pv);
            float turn=0;
            if(cam!=null)
            {
                Vector3 fwd=cam.transform.forward;
                if(state.Forward.sqrMagnitude>0.1f) turn=Vector3.Angle(state.Forward,fwd);
                state.Forward=fwd;
            }
            float dt=double.IsNaN(state.Time) ? Time.deltaTime : Mathf.Clamp(Time.deltaTime,0,0.2f);
            float speed=pv.CamMotion.w;
            float motion=Mathf.Clamp01(speed/18f+turn/8f);
            state.Fly=Mathf.Lerp(state.Fly,motion,1-Mathf.Exp(-dt*7f));
            if(lens!=null && !lens.Value)
            {
                state.Water=state.Snow=state.Fly=0;
                state.Under=underwater;
                pv.Lens=Vector4.zero;
                return;
            }
            float still=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.8f,11f,speed+turn*2.4f));
            if(underwater) state.Water=Mathf.Max(state.Water,0.42f);
            else if(state.Under) state.Water=Mathf.Max(state.Water,0.78f);
            state.Under=underwater;
            state.Water=Mathf.Clamp01(state.Water+dt*(rain*0.11f*still-0.018f-state.Fly*0.55f));
            state.Snow=Mathf.Clamp01(state.Snow+dt*(snow*0.09f*still-0.012f-state.Fly*0.48f));
            if(rain+snow>0.04f && still>0.35f)
            {
                state.Water=Mathf.Max(state.Water,rain*0.08f);
                state.Snow=Mathf.Max(state.Snow,snow*0.07f);
            }
            pv.Lens=new Vector4(1,state.Water,state.Snow,state.Fly);
        }

        VolumeCloudLayer funnelLayer;
        double funnelTime, landHeight;
        Vector4 funnel;
        int funnelChart;

        // Oxygen and an ocean identify candidate wet worlds. Warm lowlands
        // and a deep raining cell are a visual proxy, not a simulated mesocyclone.
        void PopulateWetFunnel(PlanetView view, CelestialBody body, Vector3 camera, Vector3 air, PlanetAssets assets, Matrix4x4 frame)
        {
            var layer = assets.VolumeLayers[0];
            var flat = layer.Flat;
            bool proxy = !flat.WeatherTypes;
            // These two Default decks have no cloud-type channel. Only infer a
            // localized rain core with modeled speed shear on the known recipes.
            if (proxy && (!WindField.Enabled || assets.Config?.Profile != Config.ConfigDatabase.DefaultProfile ||
                !(body.bodyName == "Kerbin" && flat.Name == "KerbinTradeWinds" ||
                  body.bodyName == "Laythe" && flat.Name == "LaytheSeaClouds") ||
                flat.CoverageMap != null || flat.AnnualWeather || flat.SurfaceClimate)) return;
            if (!body.ocean || !body.atmosphere || !body.atmosphereContainsOxygen || body.pqsController == null ||
                flat.Cirrus ||
                !stormField.Recent(layer, view.Time, Time.realtimeSinceStartup,
                    view.WorldToBody.MultiplyVector(view.CameraPosKm)) || !layer.CoverageReady) return;

            if (layer != funnelLayer || funnelChart != stormField.ChartVersion ||
                view.Time < funnelTime || view.Time - funnelTime >= 1)
            {
                funnelLayer = layer;
                funnelTime = view.Time;
                funnelChart = stormField.ChartVersion;
                funnel = Vector4.zero;
                Vector3d eye = camera;
                double meridian = Sun.Instance != null && Sun.Instance.sun != null && Sun.Instance.sun != body
                    ? body.GetLongitude(body.position + (Vector3d)view.SunDir*body.Radius) : double.NaN;
                var cells = new TornadoCells(body.bodyName, view.RadiusKm, body.rotationPeriod, view.Time,
                    body.GetLatitude(eye), body.GetLongitude(eye), meridian);
                while (cells.Next(out var candidate))
                {
                    Vector3d anchor = body.GetWorldSurfacePosition(candidate.x, candidate.y, 0);
                    if ((anchor-eye).sqrMagnitude > 40000d*40000d) continue;
                    Vector3 point = view.WorldToBody.MultiplyVector((Vector3)((anchor-body.position)*0.001));
                    Vector4 column = stormField.Sample(point);
                    if (proxy ? TornadoCells.ProxyCore(column, layer.ThicknessKm) <= 0 :
                        !TornadoCells.Convective(column)) continue;

                    double terrain = body.TerrainAltitude(candidate.x, candidate.y, true);
                    candidate.w = TornadoCells.Height(layer.BottomKm, layer.ThicknessKm, terrain);
                    if (candidate.w <= 0) continue;
                    Vector3d ground = body.GetWorldSurfacePosition(candidate.x, candidate.y, terrain);
                    point = view.WorldToBody.MultiplyVector((Vector3)((ground-body.position)*0.001));
                    column = stormField.Sample(point);
                    if (proxy)
                    {
                        float core = TornadoCells.ProxyCore(column, layer.ThicknessKm);
                        float contrast = stormField.DepthContrast(point, column.w);
                        if (core <= 0 || contrast <= 0.06f || !(BodyRegistry.Temperature(body, ground) >= 275)) continue;
                        Vector3 up = ((Vector3)(ground-body.position)).normalized;
                        var low = LocalWind(assets, frame, up, view.Time, (float)terrain+10, 10, false);
                        var high = LocalWind(assets, frame, up, view.Time, (float)terrain+1000, 1000, false);
                        candidate.z *= core * TornadoCells.ProxyGain(contrast, (high-low).magnitude);
                    }
                    else candidate.z *= TornadoCells.Strength(column, BodyRegistry.Temperature(body, ground));
                    if (candidate.z <= funnel.z) continue;
                    funnel = candidate;
                    landHeight = terrain;
                }
            }
            if (funnel.z <= 0) return;
            Vector3d centre = body.GetWorldSurfacePosition(funnel.x, funnel.y, landHeight);
            Vector3 foot = (Vector3)((centre-(Vector3d)camera)*0.001);
            float fade = Mathf.SmoothStep(0,1,Mathf.InverseLerp(38,32,foot.magnitude));
            if (fade <= 0) return;
            view.TornadoOrigin = new Vector4(foot.x,foot.y,foot.z,funnel.w);
            Vector3 tilt = Vector3.ClampMagnitude(air*0.012f,0.32f);
            view.TornadoMotion = new Vector4(tilt.x,tilt.y,tilt.z,funnel.z*fade);
        }

        void PopulateTornado(PlanetView view, CelestialBody body, Vector3 camera, Vector3 air, bool rainy, double forecast)
        {
            if (!tornadoes.Value || body.bodyName != "Earth" || body.pqsController == null ||
                view.CameraPosKm.magnitude - view.RadiusKm > 11f) return;
            if (tornadoFrame != Time.frameCount)
            {
                tornadoFrame = Time.frameCount;
                if (tornadoBody != body || !(Mathf.Abs((float)(view.Time - tornadoSampleTime)) < 1f))
                {
                    tornadoBody = body;
                    tornadoSampleTime = view.Time;
                    Vector3d position = camera;
                    tornado = Vector4.zero;
                    if (EarthWeather.TryTornado(forecast, (float)body.GetLatitude(position),
                        (float)body.GetLongitude(position), out var candidate))
                    {
                        funnelGround = body.TerrainAltitude(candidate.x, candidate.y, true);
                        if (funnelGround > 4 && funnelGround < 2600)
                        {
                            Vector3d centre = body.GetWorldSurfacePosition(candidate.x, candidate.y, funnelGround);
                            var column = stormField.Sample(view.WorldToBody.MultiplyVector((Vector3)((centre - body.position) * 0.001)));
                            if (!rainy || column.w > 0.42f) tornado = candidate;
                        }
                    }
                }
            }
            if (tornado.z <= 0f) return;
            Vector3d ground = body.GetWorldSurfacePosition(tornado.x, tornado.y, funnelGround);
            Vector3 foot = (Vector3)((ground - (Vector3d)camera) * 0.001);
            if (foot.sqrMagnitude > 38f * 38f) return;
            float height = Mathf.Lerp(1.05f, 2.45f, tornado.w);
            view.TornadoOrigin = new Vector4(foot.x, foot.y, foot.z, height);
            Vector3 tilt = Vector3.ClampMagnitude(air * 0.012f, 0.32f);
            view.TornadoMotion = new Vector4(tilt.x, tilt.y, tilt.z, tornado.z);
        }

        public void Populate(PlanetView pv,CelestialBody body,PlanetAssets a,Vector3 camera,Camera renderCamera)
        {
            PopulateEnvironment(pv,body,a,camera,renderCamera);
            // The rented view has no wave state until PopulateEnvironment
            // finishes. Delay trail extraction so submerged cameras can skip it.
            if (flightTrails.HasOwner && !pv.BelowWater)
                flightTrails.Fill(pv, body, camera, body.scaledBody != null ? body.scaledBody.transform.rotation : body.transform.rotation,
                    trailSmoke.Value && !externalTrails, DrawContrails, engines);
            if ((wingVapour.Value || DrawTips) && !pv.BelowWater && pv.UnitsToKm <= 0.001f)
                wingClouds.Fill(pv,body,camera,wingVapour.Value,DrawTips);
            if (avalanches.Value && snowCover.Value && pv.StormLayer != null && pv.UnitsToKm <= 0.001f &&
                !pv.BelowWater && HighLogic.LoadedSceneIsFlight && FlightGlobals.ready)
                avalanche.Populate(pv,body,camera,FlightGlobals.ActiveVessel);
        }

        private void PopulateEnvironment(PlanetView pv,CelestialBody body,PlanetAssets a,Vector3 camera,Camera renderCamera)
        {
            float alt=pv.CameraPosKm.magnitude-pv.RadiusKm;
            var up=pv.CameraPosKm.normalized;
            var inv=pv.WorldToBody.transpose;
            Vessel craft=HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            if(craft!=null && (craft.mainBody!=body || craft.packed || !craft.loaded)) craft=null;
            bool rainy=weather.Value && a.VolumeLayers.Count>0 &&
                (body.bodyName=="Kerbin" || body.bodyName=="Earth" || body.bodyName=="Laythe" || body.ocean && body.bodyName!="Eve");
            // Ocean state is only bound near the surface. The weather chart
            // also follows orbital cameras and must have its own body identity.
            CelestialBody weatherBody = rainy ? body : null;
            if(stormOwner!=weatherBody) { stormField.Clear(); audio.Clear(); stormOwner=weatherBody; strikeCycle=double.NaN; }
            if(rainy) stormField.Prepare(a.VolumeLayers[0], pv.Time, Time.realtimeSinceStartup);
            Vector4 column=rainy && alt<12 ? stormField.Sample(pv.WorldToBody.MultiplyVector(pv.CameraPosKm)) : Vector4.zero;
            bool oceanSurface=body.ocean && (craft==null ? groundHeightKm<=0 : craft.terrainAltitude<=0);
            var air=LocalWind(a,inv,up,pv.Time,10,10,oceanSurface);
            if (body.bodyName == "Earth") PopulateTornado(pv,body,camera,air,rainy,
                a.VolumeLayers.Count > 0 ? a.VolumeLayers[0].Flat.ForecastTime(pv.Time) : pv.Time);
            else if (tornadoes.Value && rainy && alt <= 11)
                PopulateWetFunnel(pv, body, camera, air, a, inv);
            Vector3? vesselAir = null;
            if (pv.UnitsToKm <= 0.001f) PopulatePlasma(pv,craft,camera,a,inv,ref vesselAir);
            pv.CloudShocks=cloudShocks.Value && interaction.Value;
            pv.BlastRefraction=blastRefraction.Value && explosions.Value;
            bool basins=haze.Value && basinFog.Value && (body.bodyName=="Kerbin" || body.bodyName=="Earth");
            if(alt<9 || (rainy && alt<12) || (basins && alt<=32) || craft!=null) PopulateOptics(pv,body,craft,camera,up,air,alt,column);
            // Always pin the precipitation lattice to this camera, even when
            // the weather deck is overhead. A stale anchor glued drops to the
            // cockpit and hid the backward stream of forward flight.
            pv.SurfaceFlow=Vector4.zero;
            pv.Lens=Vector4.zero;
            AnchorCamera(pv,body,camera);
            if(rainy)
            {
                // Keep the cloud map alive above the weather deck so an orbital
                // view still sees the same snowfall the surface cameras see.
                a.LastVolumeRequest=Time.frameCount;
                pv.Storm=stormField;
                pv.StormLayer=a.VolumeLayers[0];
                pv.CloudLightning=cloudLightning.Value;
                // Use the same tilted north as the rendered terrain and the
                // snow atlas. TiltEm has already rotated this frame.
                Vector3 sunBody=pv.WorldToBody.MultiplyVector(pv.SunDir.normalized);
                pv.Season=new Vector4(Mathf.Clamp(sunBody.y,-1,1),1,alt,0);
                float latitude=pv.WorldToBody.MultiplyVector(up).y;
                float terrainKm=climateBody==body && alt<=32 ? groundHeightKm : 0;
                pv.GroundKelvin=SeasonalClimate.SurfaceKelvin(latitude,pv.Season.x,terrainKm);
                pv.FreezeFraction=SeasonalClimate.Frozen(pv.GroundKelvin);
                // A scaled or orbital view exits before the local weather work.
                pv.SnowSurface=new Vector4(snowCover.Value?1:0,Compat.ConflictDetector.Has("Parallax")?1:0,
                    body.ocean?1:0,terrainKm);
            }
            bool localEffects=alt<=18;
            bool drawOcean=pv.UnitsToKm<=0.001f && body.ocean && body.pqsController!=null && body.pqsController.isActive;
            if(drawOcean) inlandIce.Populate(pv,body,alt);
            // Terrain can rise above the local weather cutoff in rescaled systems.
            bool fogPatch=basins && pv.RadiationFog>0;
            pv.TerrainShadows=terrain.Value && alt<=32;
            pv.CloudClearance=cloudClearance.Value && alt<=32 && pv.UnitsToKm<=0.001f &&
                a.VolumeLayers.Count>0 && FeatureRegistry.Get<Clouds.VolumeCloudFeature>()?.CanDraw==true;
            pv.MountainClouds=pv.CloudClearance && mountainClouds.Value;
            pv.TerrainLift=pv.CloudClearance && terrainLift.Value && wind.Value && air.sqrMagnitude>1;
            if(alt<=32 && (fogPatch || pv.TerrainShadows || pv.CloudClearance || (localEffects && (drawOcean || (rainy && snowCover.Value)))))
            {
                patch.Sample(pv,body,air);
                if(fogPatch) patch.BindFog(pv);
            }
            Vector3 offset=craft!=null ? (Vector3)(craft.GetWorldPos3D()-(Vector3d)camera)*0.001f : Vector3.zero;
            if(craft!=null && pv.UnitsToKm<=0.001f && offset.sqrMagnitude<64 &&
                a.VolumeLayers.Count>0 && FeatureRegistry.Get<Clouds.VolumeCloudFeature>()?.CanDraw==true)
                aircraftShadow.Populate(pv,craft,camera,a.VolumeLayers);
            // Cloud heights come from the active planet pack. Surface and ocean
            // cutoffs do not bound a vessel passing through an upper cloud deck.
            if(interaction.Value && craft!=null && pv.UnitsToKm<=0.001f &&
                VolumeCloudPass.WakeInRange(a.VolumeLayers,(float)craft.altitude*0.001f,offset.sqrMagnitude) &&
                FeatureRegistry.Get<Clouds.VolumeCloudFeature>()?.CanDraw==true)
            {
                var flow=vesselAir ?? LocalWind(a,inv,craft.upAxis,pv.Time,(float)craft.altitude,(float)craft.radarAltitude,body.ocean && craft.terrainAltitude<=0);
                wake.Fill(pv,craft,camera,flow,engines);
            }
            else wake.Clear();
            // Scaled map coordinates cannot advance the suspended local ocean.
            if(pv.UnitsToKm>0.001f && seaReady)
            {
                UpdateLens(pv,renderCamera,0,0,false);
                return;
            }
            if(!localEffects && !drawOcean)
            {
                if(seaReady) PlanetPasses.ReleaseWater();
                seaReady=false;floating=null;
                UpdateLens(pv,renderCamera,0,0,false);
                return;
            }
            bool jets=WindField.Enabled && jetWind.Value && craft!=null && engines.Owner==craft && engines.Count>0;
            if(jets && interaction.Value)
            {
                engines.SurfaceWash(pv,offset,body.ocean && craft.terrainAltitude<=0);
                pv.WaterAxis=air;
            }
            if(interaction.Value && craft!=null && craft.Landed)
            {
                wheels.Dust(pv,craft,camera,column);
                pv.WaterAxis=air;
            }
            if(!rainy && !drawOcean)
            {
                if(seaReady) PlanetPasses.ReleaseWater();
                seaReady=false; floating=null; owner=null;
                UpdateLens(pv,renderCamera,0,0,false);
                return;
            }
            if(owner!=body) { owner=body; seaReady=false; last=pv.Time; surface.Clear(); waterTrail.Clear(); }
            double elapsedTime=pv.Time-last;
            float elapsed=Mathf.Clamp((float)elapsedTime,0,20);
            last=pv.Time;
            float clock=(float)(pv.Time%4096.0);
            Vector3 pole=inv.MultiplyVector(Vector3.up);
            Vector3 east=Vector3.Cross(pole,up);
            if(east.sqrMagnitude<0.001f) east=Vector3.Cross(inv.MultiplyVector(Vector3.right),up);
            pv.WaterEast=east.normalized;
            Vector3d planet=body.position;
            Vector3d pos=QuaternionD.Inverse(body.scaledBody!=null ? body.scaledBody.transform.rotation : body.transform.rotation)*
                ((Vector3d)camera-planet);
            // A solver grid follows one vessel. Detect jumps in the body
            // frame so a camera move or floating-origin shift keeps the wake.
            if(drawOcean)
            {
                Vector3d wakePosition=pos+(Vector3d)pv.WorldToBody.MultiplyVector(offset)*1000;
                if(craft!=floating || elapsedTime<0 || elapsedTime>=12 ||
                    (craft!=null && (wakePosition-lastWakePosition).sqrMagnitude>=1000000))
                {
                    surface.Clear();
                    waterTrail.Clear();
                }
                lastWakePosition=wakePosition;
            }
            // Wrap in metres before conversion to float, even at RSS scale.
            // Integrate tangent displacement in double precision. The world
            // origin can jump and the Body rotates during time warp.
            Vector3d delta=pos-lastPosition;
            lastPosition=pos;
            Vector2 moved=Vector2.zero;
            if(delta.sqrMagnitude<100000000)
            {
                moved.x=(float)Vector3d.Dot(delta,pv.WorldToBody.MultiplyVector(pv.WaterEast));
                moved.y=(float)Vector3d.Dot(delta,pv.WorldToBody.MultiplyVector(Vector3.Cross(up,pv.WaterEast)));
                surfaceX+=moved.x;
                surfaceY+=moved.y;
            }
            // Subtract the radius in double precision, before rounding to
            // shader floats. At RSS scale float planet coordinates lose ~0.5 m.
            float eyeMetres=(float)(((Vector3d)camera-planet).magnitude-body.Radius);
            float oceanWeight=drawOcean ? 1f : 0f;
            bool replaceOcean=drawOcean && LayerMask.NameToLayer("Water")>=0;
            pv.OceanOrigin=new Vector4((float)(surfaceX%4096),(float)(surfaceY%4096),eyeMetres,replaceOcean?1:0);
            if(rainy && localEffects)
            {
                pv.Moisture=air.magnitude;
                if(weatherEvents.Value && pv.UnitsToKm<=0.001f && alt<12)
                    PopulateEvents(pv,column,oceanSurface,air,up);
                if(craft!=null)
                    pv.SnowExclusion=new Vector4(offset.x,offset.y,offset.z,Mathf.Max(0.001f,craft.vesselSize.magnitude*0.00048f));
                LocalWeather(pv,up,column,alt,clock,oceanSurface,a.VolumeLayers[0].Flat);
            }
            if(craft!=null)
            {
                Vector3 flight=(Vector3)craft.srf_velocity;
                pv.SurfaceFlow=new Vector4(flight.x,flight.y,flight.z,flight.magnitude);
            }
            else pv.SurfaceFlow=Vector4.zero;
            pv.Surface=new Vector4(eyeMetres>=0 || replaceOcean ? oceanWeight : 0,
                rainy ? column.y : 0,rainy ? column.z : 0,clock);
            pv.WaterAxis=air;
            if(jets && rainy) engines.Precipitation(pv,offset);
            Vector4 pressure=Vector4.zero;
            if(pv.Surface.x>0)
            {
                if(localEffects)
                {
                    waterTrail.Configure(waterQuality.Value,waterRange.Value);
                    if(craft!=null && offset.sqrMagnitude<1) pressure=VesselWaterWake(pv,craft,air);
                    waterTrail.Populate(pv,pos.x,pos.y,pos.z);
                }
                Waves(pv,air,up,elapsed);
                gravity=Mathf.Max(0.1f,(float)(body.gravParameter/(body.Radius*body.Radius)));
                pv.SeaGravity = gravity;
                WindSwell.Advance(swellWave,swell,gravity,moved,elapsed);
                swellWave.CopyTo(pv.Swell,0);
                floating=craft;waveFrame=Time.frameCount;
                waveEast=pv.WaterEast; waveNorth=Vector3.Cross(up,waveEast);
                craftOffset=new Vector2(Vector3.Dot(offset,waveEast),Vector3.Dot(offset,waveNorth))*1000;
                if(interaction.Value && craft!=null && pressure.w>0.14f && offset.sqrMagnitude<0.04f)
                {
                    Vector2 at=craftOffset+new Vector2(pressure.x,pressure.y);
                    float crest=WindSwell.Height(swellWave,at);
                    Vector3 centre=waveEast*at.x+waveNorth*at.y+up*(crest-eyeMetres);
                    Vector3 heading=Vector3.ProjectOnPlane((Vector3)craft.srf_velocity,up).normalized;
                    pv.AddSpray(centre,heading,up,pressure.z,pressure.w,craft.Splashed,gravity);
                }
            }
            else { if(seaReady) PlanetPasses.ReleaseWater(); seaReady=false;floating=null; }
            if(ripples.Value && craft!=null && offset.sqrMagnitude<1 &&
                (((pressure.w>0 || craft.Splashed || (jets && craft.altitude<95)) && pv.Surface.x>0) ||
                 ((craft.Landed || (jets && craft.radarAltitude<95)) && pv.Surface.y>0.05f)))
                surface.Update(pv,craft,offset,up,jets ? engines : null,pressure,
                    waterQuality.Value,waterRange.Value,waterResponse.Value);
            else surface.Clear();
            if (pv.Surface.x > 0 && pv.OceanOrigin.w > 0) pv.CacheClearance();
            if (rainy && jetHeat.Value && pv.UnitsToKm <= 0.001f && !pv.BelowWater)
                heatMarks.Fill(pv, body, camera);
            UpdateLens(pv,renderCamera,pv.Weather.x,pv.Weather.y,pv.BelowWater);
        }
    }
}
