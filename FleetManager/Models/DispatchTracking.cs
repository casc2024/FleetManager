using System.Text.Json;
using System.Text.Json.Nodes;

namespace FleetManager.Models;

public record DispatchFence(double Latitude,double Longitude,double RadiusMeters);
public record DispatchFix(long Id,DateTimeOffset At,double Latitude,double Longitude,double? Accuracy,double? Speed,DispatchFence? Pickup,DispatchFence? Delivery,int? ExitDelaySeconds=null);
public record DispatchGeoEvent(string Id,string Zone,string Type,DateTimeOffset At,long LocationId,double? DwellSeconds);
public record DispatchTrip(DateTimeOffset Start,DateTimeOffset End,double Seconds);
public record DispatchTrackingReport(int Samples,int RejectedSamples,int Gaps,double CoveredSeconds,double StationarySeconds,double DistanceMeters,
    IReadOnlyList<DispatchGeoEvent> Events,IReadOnlyList<DispatchTrip> OutboundTrips,IReadOnlyList<DispatchTrip> ReturnTrips,IReadOnlyList<DispatchTrip> Cycles);

/// <summary>Deterministic observations from immutable GPS fixes; never fills missing intervals.</summary>
public static class DispatchTracking
{
    public const int MaxGapSeconds=120;
    public static double Distance(double lat,double lon,double lat2,double lon2){const double r=6371000;double Rad(double x)=>x*Math.PI/180;var a=Math.Pow(Math.Sin(Rad(lat2-lat)/2),2)+Math.Cos(Rad(lat))*Math.Cos(Rad(lat2))*Math.Pow(Math.Sin(Rad(lon2-lon)/2),2);return r*2*Math.Atan2(Math.Sqrt(Math.Clamp(a,0,1)),Math.Sqrt(Math.Clamp(1-a,0,1)));}
    public static DispatchFence? Fence(JsonNode? node)=>node==null?null:node.Deserialize<DispatchFence>(new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
    public static bool Valid(DispatchFence f)=>double.IsFinite(f.Latitude)&&double.IsFinite(f.Longitude)&&double.IsFinite(f.RadiusMeters)&&Math.Abs(f.Latitude)<=90&&Math.Abs(f.Longitude)<=180&&f.RadiusMeters is >=50 and <=2000;
    sealed class Boundary {
        public bool? Inside;public bool? Candidate;public DateTimeOffset CandidateAt;public long CandidateId;public DateTimeOffset? Entered;
        public void Reset(){Inside=null;Candidate=null;Entered=null;}
        public DispatchGeoEvent? Observe(DispatchFix p,DispatchFence? fence,string zone){
            if(fence==null||!Valid(fence)||p.Accuracy==null||p.Accuracy>Math.Min(50,fence.RadiusMeters/2))return null;
            var distance=Distance(fence.Latitude,fence.Longitude,p.Latitude,p.Longitude);bool? inside=distance+p.Accuracy<=fence.RadiusMeters?true:distance-p.Accuracy>=fence.RadiusMeters+30?false:null;
            if(inside==null){Candidate=null;return null;}if(inside==Inside){Candidate=null;return null;}
            if(inside!=Candidate){Candidate=inside;CandidateAt=p.At;CandidateId=p.Id;if(!(inside==false&&Inside==true&&p.ExitDelaySeconds==0))return null;}if((p.At-CandidateAt).TotalSeconds<(inside==false&&Inside==true?(p.ExitDelaySeconds??20):20))return null;
            var initial=Inside==null;Inside=inside;Candidate=null;
            if(inside==true){Entered=initial?null:CandidateAt;return new($"{CandidateId}:{zone}:"+(initial?"observed_inside":"enter"),zone,initial?"observed_inside":"enter",CandidateAt,CandidateId,null);}
            var duration=Entered is {} entry?(CandidateAt-entry).TotalSeconds:(double?)null;Entered=null;
            return initial?null:new($"{CandidateId}:{zone}:exit",zone,"exit",CandidateAt,CandidateId,duration);
        }
    }
    public static DispatchTrackingReport Calculate(IEnumerable<DispatchFix> input){
        var points=input.OrderBy(p=>p.At).ThenBy(p=>p.Id).ToArray();var events=new List<DispatchGeoEvent>();var outbound=new List<DispatchTrip>();var returns=new List<DispatchTrip>();var cycles=new List<DispatchTrip>();
        var pickup=new Boundary();var delivery=new Boundary();DispatchFix? last=null;DateTimeOffset? departPickup=null,departDelivery=null,cycleStart=null;
        var rejected=0;var gaps=0;double covered=0,distance=0,idle=0,stationaryRun=0;bool interrupted=false;
        void Break(){pickup.Reset();delivery.Reset();departPickup=null;departDelivery=null;cycleStart=null;stationaryRun=0;}
        foreach(var p in points){
            if(p.Accuracy is not >=0 or >50||!double.IsFinite(p.Accuracy.Value)||!double.IsFinite(p.Latitude)||!double.IsFinite(p.Longitude)||Math.Abs(p.Latitude)>90||Math.Abs(p.Longitude)>180){rejected++;interrupted=true;continue;}
            var seconds=last==null?0:(p.At-last.At).TotalSeconds;var meters=last==null?0:Distance(last.Latitude,last.Longitude,p.Latitude,p.Longitude);
            if(last!=null&&seconds<=0){rejected++;continue;}
            if(last!=null&&meters/seconds>60){rejected++;interrupted=true;continue;}
            var changed=last!=null&&(p.Pickup!=last.Pickup||p.Delivery!=last.Delivery||p.ExitDelaySeconds!=last.ExitDelaySeconds);
            if(last!=null&&(interrupted||seconds>MaxGapSeconds||changed)){gaps++;Break();}else if(last!=null){
                covered+=seconds;distance+=meters;
                var stopped=(p.Speed is >=0 and <=0.5&&last.Speed is >=0 and <=0.5&&meters<=p.Accuracy.Value+last.Accuracy!.Value+seconds*0.5)||(meters+p.Accuracy.Value+last.Accuracy!.Value)/seconds<=0.5;
                if(stopped){var before=stationaryRun;stationaryRun+=seconds;if(stationaryRun>=120)idle+=before<120?stationaryRun:seconds;}else stationaryRun=0;
            }
            interrupted=false;
            foreach(var e in new[]{pickup.Observe(p,p.Pickup,"pickup"),delivery.Observe(p,p.Delivery,"delivery")}.OfType<DispatchGeoEvent>()){
                events.Add(e);
                if(e.Zone=="pickup"&&e.Type=="enter"){cycleStart=e.At;if(departDelivery is {} d&&e.At>d)returns.Add(new(d,e.At,(e.At-d).TotalSeconds));departDelivery=null;}
                if(e.Zone=="pickup"&&e.Type=="exit")departPickup=e.At;
                if(e.Zone=="delivery"&&e.Type=="enter"){if(departPickup is {} d&&e.At>d)outbound.Add(new(d,e.At,(e.At-d).TotalSeconds));departPickup=null;}
                if(e.Zone=="delivery"&&e.Type=="exit"){departDelivery=e.At;if(cycleStart is {} d)cycles.Add(new(d,e.At,(e.At-d).TotalSeconds));cycleStart=null;}
            }
            last=p;
        }
        return new(points.Length,rejected,gaps,covered,idle,distance,events,outbound,returns,cycles);
    }
}
