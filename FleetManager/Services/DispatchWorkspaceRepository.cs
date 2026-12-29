using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using NpgsqlTypes;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    readonly string connection;
    readonly int defaultGeofenceDelay;
    readonly DispatchTenantScope? tenant;
    readonly bool storeReviewEnabled;
    public DispatchWorkspaceRepository(IConfiguration cfg,DispatchTenantScope? tenant=null){this.tenant=tenant;connection=FlotaRepositorioPostgres.ConstruirCadenaConexion(cfg);defaultGeofenceDelay=DispatchOrderForm.DefaultDelay(cfg["Dispatch:GeofenceExitDelaySeconds"]);storeReviewEnabled=cfg.GetValue<bool>("StoreReview:Enabled");}
    async Task<NpgsqlConnection> Open(CancellationToken ct){var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);try{if(tenant!=null)await tenant.Apply(cn,ct);return cn;}catch{await cn.DisposeAsync();throw;}}
    async Task<NpgsqlConnection> OpenForSecret(string kind,string secret,CancellationToken ct){var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);try{if(tenant!=null)await tenant.Apply(cn,ct,kind,secret);return cn;}catch{await cn.DisposeAsync();throw;}}
    static NpgsqlCommand Command(NpgsqlConnection cn,NpgsqlTransaction? tx,string sql,params (string Key,object? Value)[] args){var cmd=new NpgsqlCommand(sql,cn,tx);foreach(var a in args)cmd.Parameters.AddWithValue(a.Key,a.Value??DBNull.Value);return cmd;}
    static async Task<JsonArray> Rows(NpgsqlConnection cn,NpgsqlTransaction? tx,string sql,CancellationToken ct,params (string Key,object? Value)[] args){await using var cmd=Command(cn,tx,sql,args);await using var rd=await cmd.ExecuteReaderAsync(ct);var rows=new JsonArray();while(await rd.ReadAsync(ct))rows.Add(JsonNode.Parse(rd.GetString(0)));return rows;}
    static async Task Execute(NpgsqlConnection cn,NpgsqlTransaction tx,string sql,CancellationToken ct,params (string Key,object? Value)[] args){await using var cmd=Command(cn,tx,sql,args);await cmd.ExecuteNonQueryAsync(ct);}
    static async Task<long> Scalar(NpgsqlConnection cn,NpgsqlTransaction? tx,string sql,CancellationToken ct,params (string Key,object? Value)[] args){await using var cmd=Command(cn,tx,sql,args);return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));}
    static async Task Lock(NpgsqlConnection cn,NpgsqlTransaction tx,CancellationToken ct)=>await Execute(cn,tx,"SELECT pg_advisory_xact_lock(450027)",ct);
    static long Id(JsonObject d,string key="id")=>(long)(Number(d,key)??0);
    const string ProjectSelect="SELECT (p.data||jsonb_build_object('id',p.id_project,'code','PROJ-'||lpad(p.id_project::text,greatest(6,length(p.id_project::text)),'0'),'revision',p.revision,'createdAt',p.created_at,'createdBy',p.created_by,'updatedAt',p.updated_at,'updatedBy',p.updated_by))::text FROM dispatch.project p";
    const string OrderSelect="""
      SELECT (jsonb_build_object('customer','','name',o.order_no,'vendor','','customerRate',o.freight_rate,'vendorRate',o.freight_rate,'driverRate',0,'requestedTons',0,'equipmentType','')||o.workspace_data||
        jsonb_build_object('id',o.id_order,'orderNo',o.order_no,'projectId',o.project_id,'revision',o.revision,'status',o.status,'pickup',COALESCE(o.pickup,''),'delivery',COALESCE(o.delivery,''),
        'material',COALESCE(o.material,''),'scheduledStart',COALESCE(o.pickup_time,''),'requestedLoads',o.scheduled_loads,'rateType',o.rate_type,'instructions',COALESCE(o.instructions,''),
        'serviceDate',COALESCE(o.workspace_data->>'serviceDate',to_char(o.created_at AT TIME ZONE 'America/Chicago','YYYY-MM-DD')),'createdAt',o.created_at,'createdBy',o.created_by))::text
      FROM dispatch.dispatch_order o
      """;
    const string JobSelect="""
      SELECT (j.data||jsonb_build_object('id',j.id_job,'orderId',j.id_order,'driverId',j.id_driver,'driverName',COALESCE(j.data->'historicalSnapshot'->>'driverName',d.name),'driverPhone',d.phone,'driverTimeZone',COALESCE(d.profile->>'timeZone','America/Chicago'),'token',j.token,'revision',j.revision,
      'status',CASE WHEN j.is_legacy AND j.data->>'status'='Unassigned' THEN 'Unassigned' WHEN j.is_legacy THEN o.status ELSE j.data->>'status' END,'orderStatus',o.status,'legacy',j.is_legacy,'createdAt',j.created_at,'updatedAt',j.updated_at))::text
      FROM dispatch.job j LEFT JOIN dispatch.driver d ON d.id_driver=j.id_driver JOIN dispatch.dispatch_order o ON o.id_order=j.id_order
      """;
    const string TicketSelect="""
      SELECT jsonb_build_object('id',t.id_ticket,'orderId',t.id_order,'jobId',COALESCE(t.id_job,legacy.id_job),'loadNo',t.load_no,'ticketNumber',COALESCE(t.ticket_number,''),'truck',COALESCE(t.truck,''),
      'grossLb',t.gross_lb,'tareLb',t.tare_lb,'netLb',t.net_lb,'netTons',t.net_tons,'rate',t.rate,'freight',t.freight,'status',t.status,'hasPhoto',t.photo IS NOT NULL,'revision',t.revision,'review',t.review_data,'createdAt',t.created_at,'createdBy',t.created_by)::text
      FROM dispatch.ticket t JOIN dispatch.dispatch_order o ON o.id_order=t.id_order
      LEFT JOIN dispatch.job legacy ON legacy.id_order=o.id_order AND legacy.id_driver=o.id_driver AND legacy.is_legacy
      """;
    public async Task<JsonObject> State(CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var projects=await Rows(cn,tx,ProjectSelect+" ORDER BY p.id_project DESC",ct);
        var orders=await Rows(cn,tx,OrderSelect+" ORDER BY o.id_order DESC",ct);
        var jobs=await Rows(cn,tx,JobSelect+" ORDER BY j.id_job",ct);
        var tickets=await Rows(cn,tx,TicketSelect+" ORDER BY t.id_ticket",ct);
        var drivers=await ReadFleetDrivers(cn,tx,ct);
        var locations=await Rows(cn,tx,"SELECT DISTINCT ON(id_job) jsonb_build_object('jobId',id_job,'latitude',latitude,'longitude',longitude,'accuracy',accuracy,'recordedAt',coalesce(captured_at,recorded_at))::text FROM dispatch.location ORDER BY id_job,coalesce(captured_at,recorded_at) DESC,id_location DESC",ct);
        Decorate(projects,orders,jobs,tickets);
        var materials=await ReadMaterials(cn,tx,ct);
        var configuration=await ReadConfiguration(cn,tx,ct);var accounts=await ReadAccounts(cn,tx,ct);var equipment=await ReadEquipment(cn,tx,ct);
        if(tenant?.VendorId is {} ownVendor)foreach(var order in orders.OfType<JsonObject>()){
            var ownJobs=jobs.OfType<JsonObject>().Where(j=>Number(j,"orderId")==Id(order)&&Number(j,"vendorId")==ownVendor).ToArray();
            if(ownJobs.Length==0)continue;
            var limits=order["vendorAllocationLimits"]?.DeepClone() as JsonObject??new();limits[ownVendor.ToString()]=(await ReadVendorAllocationLimit(cn,tx,order,ownVendor,ownJobs,ct)).DeepClone();order["vendorAllocationLimits"]=limits;
        }
        await tx.CommitAsync(ct);
        await DecorateCompanyAssignments(orders,jobs,ct);
        var dispatchCompanies=await DispatchCompanies(ct);
        return new(){["projects"]=projects,["orders"]=orders,["jobs"]=jobs,["tickets"]=tickets,["drivers"]=drivers,["locations"]=locations,["materials"]=materials,["configuration"]=configuration,["accounts"]=accounts,["equipment"]=equipment,["dispatchCompanies"]=dispatchCompanies};
    }
    public static void Decorate(JsonArray projects,JsonArray orders,JsonArray jobs,JsonArray tickets)
    {
        foreach(var t in tickets.OfType<JsonObject>())t["duplicate"]=Text(t,"status")!="Voided"&&Text(t,"ticketNumber")!=""&&tickets.OfType<JsonObject>().Count(x=>Text(x,"status")!="Voided"&&Text(x,"ticketNumber").Equals(Text(t,"ticketNumber"),StringComparison.OrdinalIgnoreCase))>1;
        foreach(var row in projects.Concat(orders).Concat(jobs).OfType<JsonObject>())foreach(var key in new[]{"customerRate","vendorRate","driverRate"})row[key+"Type"]=RateBasis(row,key);
        foreach(var job in jobs.OfType<JsonObject>()) {
            var approved=tickets.OfType<JsonObject>().Where(t=>Number(t,"jobId")==Id(job)&&Text(t,"status")=="Approved").ToArray();
            var tons=approved.Sum(t=>Number(t,"netTons")??0);var hours=Hours(job);
            decimal? Bill(string key)=>Flag(job,key+"Pending")?null:RateBasis(job,key)=="ton"&&approved.Any(t=>Number(t,"netTons")==null)?null:Charge(RateBasis(job,key),Number(job,key)??0,tons,approved.Length,hours);
            job["approvedLoads"]=approved.Length;job["approvedTons"]=tons;job["hours"]=hours;
            job["receivable"]=Bill("customerRate");job["payable"]=Bill("vendorRate");job["driverPay"]=Bill("driverRate");
            job["margin"]=Bill("customerRate")-Bill("vendorRate");
        }
        foreach(var order in orders.OfType<JsonObject>()) {
            var js=jobs.OfType<JsonObject>().Where(j=>Number(j,"orderId")==Id(order)).ToArray();
            var ts=tickets.OfType<JsonObject>().Where(t=>Number(t,"orderId")==Id(order)&&Text(t,"status")!="Voided").ToArray();
            order["jobCount"]=js.Length;order["completedJobs"]=js.Count(j=>Text(j,"status")=="Completed");
            order["ticketCount"]=ts.Length;order["approvedLoads"]=ts.Count(t=>Text(t,"status")=="Approved");order["approvedTons"]=ts.Where(t=>Text(t,"status")=="Approved").Sum(t=>Number(t,"netTons")??0);
        }
        foreach(var project in projects.OfType<JsonObject>()) {
            var os=orders.OfType<JsonObject>().Where(o=>Number(o,"projectId")==Id(project)).ToArray();
            project["orderCount"]=os.Length;project["completedJobs"]=os.Sum(o=>Number(o,"completedJobs")??0);
            project["ticketCount"]=os.Sum(o=>Number(o,"ticketCount")??0);project["deliveredTons"]=os.Sum(o=>Number(o,"approvedTons")??0);
        }
    }
    public async Task<Resultado> SaveProject(WorkspaceCommand req,string user,string? ip,CancellationToken ct)
    {
        var uploads=ProjectUploads(req.Data);if(uploads.Error!=null)return Resultado.Mal(uploads.Error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=req.Id is >0?(await Rows(cn,tx,ProjectSelect+" WHERE p.id_project=@id FOR UPDATE",ct,("id",req.Id))).OfType<JsonObject>().FirstOrDefault():null;
        if(req.Id is >0&&(before==null||Id(before,"revision")!=req.Revision))return Resultado.Mal("Project changed. Refresh before saving.");
        var patch=(JsonObject)req.Data.DeepClone();if(await ResolveProjectCustomer(cn,tx,before,req.Data,patch,ct) is {} customerError)return Resultado.Mal(customerError);
        if(patch.ContainsKey("vendor")&&Text(patch,"vendor")!=""&&Text(patch,"vendor")!=Text(before??new(),"vendor")){
            var vendors=await ReadAccounts(cn,tx,ct);
            if(!vendors.OfType<JsonObject>().Any(a=>!Flag(a,"deleted")&&DispatchAccount.IsFleet(a)&&Text(a,"name")==Text(patch,"vendor")))return Resultado.Mal("Select a Vendor account from Settings / Accounts.");
        }
        var after=Merge("project",before,patch);if(await ValidateMaterialVendor(cn,tx,after,before,ct) is {} supplierError)return Resultado.Mal(supplierError);await ApplyConfiguredFences(cn,tx,before,after,await ReadConfiguration(cn,tx,ct),ct);if(Validate("project",after) is {} error)return Resultado.Mal(error);
        long id;
        if(before==null)id=await Scalar(cn,tx,"INSERT INTO dispatch.project(data,created_by,updated_by) VALUES(@data::jsonb,@u,@u) RETURNING id_project",ct,("data",after.ToJsonString()),("u",user));
        else {id=req.Id!.Value;await Execute(cn,tx,"UPDATE dispatch.project SET data=@data::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_project=@id",ct,("data",after.ToJsonString()),("u",user),("id",id));}
        await Audit(cn,tx,"project",id,before,after,user,ip,ct,project:id);await SaveProjectFiles(cn,tx,id,uploads.Files,user,ip,ct);await RegisterSites(cn,tx,after,"project",id,user,ip,ct);await tx.CommitAsync(ct);
        return Resultado.Bien("Project saved. Existing order rates were not changed.",new{id,code="PROJ-"+id.ToString("D6")});
    }
    public async Task<Resultado> DeleteProject(long id,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,ProjectSelect+" WHERE p.id_project=@id FOR UPDATE",ct,("id",id))).OfType<JsonObject>().FirstOrDefault();
        if(before==null)return Resultado.Mal("Project not found.");
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket t JOIN dispatch.dispatch_order o ON o.id_order=t.id_order WHERE o.project_id=@id",ct,("id",id))>0)return Resultado.Mal("A project with tickets cannot be deleted, including pending, rejected or voided tickets. Deactivate the project to preserve its history.");
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.dispatch_order WHERE project_id=@id",ct,("id",id))>0)return Resultado.Mal("A project with orders cannot be deleted. Change its status instead.");
        await Execute(cn,tx,"DELETE FROM dispatch.project WHERE id_project=@id",ct,("id",id));await Audit(cn,tx,"project",id,before,null,user,ip,ct,project:id);await tx.CommitAsync(ct);return Resultado.Bien("Project deleted.");
    }
    public async Task<Resultado> SaveOrder(WorkspaceCommand req,string user,string? ip,CancellationToken ct,string? requestorName=null,long? requestorUserId=null)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=req.Id is >0?(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@id FOR UPDATE",ct,("id",req.Id))).OfType<JsonObject>().FirstOrDefault():null;
        if(req.Id is >0&&(before==null||Id(before,"revision")!=req.Revision))return Resultado.Mal("Order changed. Refresh before saving.");
        if(before!=null&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job WHERE id_order=@o AND data ? 'assignedCompanyId'",ct,("o",req.Id))>0)return Resultado.Mal("Recall company assignments before changing the source order.");
        var projectId=Number(req.Data,"projectId")??(before==null?0:Number(before,"projectId")??0);
        var project=(await Rows(cn,tx,ProjectSelect+" WHERE p.id_project=@p",ct,("p",(long)projectId))).OfType<JsonObject>().FirstOrDefault();
        if(project==null)return Resultado.Mal("Select an existing project.");
        if(before==null&&Text(project,"status")!="Active")return Resultado.Mal("New orders require an active project.");
        var selectionInput=before==null?req.Data:(JsonObject)before.DeepClone();
        if(before!=null)foreach(var pair in req.Data)selectionInput[pair.Key]=pair.Value?.DeepClone();
        var selected=DispatchProjectDetails.ForOrder(project,selectionInput);
        var patch=(JsonObject)req.Data.DeepClone();
        if(req.Data["applyProjectRates"]!=null){
            if(req.Data["applyProjectRates"] is not JsonValue flag||!flag.TryGetValue<bool>(out var apply))return Resultado.Mal("Invalid project rate selection.");
            if(apply){
                if(Number(req.Data,"rateProjectRevision")!=Number(project,"revision"))return Resultado.Mal("Project rates changed. Refresh the project selection before applying rates.");
                if(!selected.SiteMatch&&!selected.MaterialMatch)return Resultado.Mal("No project rates match this pickup site and material.");
                foreach(var key in (selected.SiteMatch?DispatchProjectDetails.RateKeys:[]).Concat(selected.MaterialMatch?DispatchProjectDetails.MaterialKeys:[]))patch[key]=selected.Defaults[key]?.DeepClone();
            }
        }
        var configuration=await ReadConfiguration(cn,tx,ct);if(before==null&&!req.Data.ContainsKey("geofenceDelaySeconds")&&Number(configuration,"revision")>0)patch["geofenceDelaySeconds"]=configuration["exitDelay"]?.DeepClone();
        if(DispatchOrderForm.Prepare(project,before,req.Data,patch,(int)(Number(configuration,"exitDelay")??defaultGeofenceDelay)) is {} formError)return Resultado.Mal(formError);
        if(before==null&&!patch.ContainsKey("status"))patch["status"]="Assigned";
        patch["requestor"]=before?["requestor"]?.DeepClone()??JsonValue.Create(requestorName??user);var after=Merge("order",before??selected.Defaults,patch);if(await ValidateMaterialVendor(cn,tx,after,before,ct) is {} supplierError)return Resultado.Mal(supplierError);await ApplyConfiguredFences(cn,tx,before,after,configuration,ct);if(Validate("order",after) is {} error)return Resultado.Mal(error);
        if(req.Data.ContainsKey("orderMaterials")&&await ValidateOrderMaterialCatalog(cn,tx,before,after,ct) is {} materialError)return Resultado.Mal(materialError);
        TruckPlan? plan=null;var adjustLoadTargets=false;
        if(after.ContainsKey("truckCount")){
            var calculated=DispatchTruckPlan.Calculate(after);if(calculated.Error!=null)return Resultado.Mal(calculated.Error);plan=calculated.Plan;
            var allocationChanges=before==null?Array.Empty<string>():DispatchTruckPlan.ChangedAllocationFields(before,after);
            adjustLoadTargets=before!=null&&Text(before,"orderUnit")=="load"&&Text(after,"orderUnit")=="load"&&allocationChanges.Length==1&&allocationChanges[0]=="quantityPerTruck";
            if(adjustLoadTargets&&Text(before!,"status") is "Completed" or "Cancelled")return Resultado.Mal("Closed orders cannot have their load targets changed.");
            if(before!=null&&allocationChanges.Length>0&&!adjustLoadTargets&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job j WHERE id_order=@o AND (j.data->>'releasedAt' IS NOT NULL OR j.data->>'startAt' IS NOT NULL OR EXISTS(SELECT 1 FROM dispatch.ticket t WHERE t.id_job=j.id_job))",ct,("o",req.Id))>0)return Resultado.Mal("This order has released jobs or tickets. Units, capacity and Running cannot be overwritten. Load counts can be adjusted without changing existing tickets.");
            after["plannedLoads"]=plan!.TotalLoads;after["plannedQuantity"]=plan.TotalQuantity;after["requestedLoads"]=plan.TotalLoads;after["requestedTons"]=plan.EstimatedTons??0;after["loadsPerTruck"]=plan.LoadsPerTruck;after["requestor"]=before?["requestor"]?.DeepClone()??JsonValue.Create(requestorName??user);
        }
        else after["requestor"]=before?["requestor"]?.DeepClone()??JsonValue.Create(requestorName??user);
        after["requestorUserId"]=before?["requestorUserId"]?.DeepClone()??(requestorUserId==null?null:JsonValue.Create(requestorUserId.Value));
        if(plan!=null)await EnsureOrderPlanning(cn,tx,user,ip,ct);
        var sql=before==null?"""
          INSERT INTO dispatch.dispatch_order(project_id,pickup,delivery,material,pickup_time,scheduled_loads,rate_type,freight_rate,status,instructions,created_by,workspace_data)
          VALUES(@p,@pickup,@delivery,@material,@start,@loads,@unit,@rate,@status,@ins,@u,@data::jsonb) RETURNING id_order
          """:"""
          UPDATE dispatch.dispatch_order SET project_id=@p,pickup=@pickup,delivery=@delivery,material=@material,pickup_time=@start,scheduled_loads=@loads,rate_type=@unit,freight_rate=@rate,status=@status,
          instructions=@ins,workspace_data=@data::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_order=@id RETURNING id_order
          """;
        var id=await Scalar(cn,tx,sql,ct,("p",(long)projectId),("pickup",Text(after,"pickup")),("delivery",Text(after,"delivery")),("material",Text(after,"material")),("start",Text(after,"scheduledStart")),("loads",(int)(Number(after,"requestedLoads")??1)),("unit",Text(after,"rateType")),("rate",Number(after,"vendorRate")??0),("status",Text(after,"status")),("ins",Text(after,"instructions")),("u",user),("data",after.ToJsonString()),("id",req.Id??0));
        if(before==null)await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET order_no='ORD-'||lpad(id_order::text,6,'0') WHERE id_order=@id",ct,("id",id));
        if(adjustLoadTargets&&plan!=null){
            var activeJobs=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@id FOR UPDATE OF j",ct,("id",id))).OfType<JsonObject>().Where(j=>Text(j,"status") is not ("Completed" or "Cancelled" or "Ended" or "Declined"));
            foreach(var job in activeJobs)if(await UpdateJobLoadTarget(cn,tx,job,plan.LoadsPerTruck,user,ip,ct) is {} loadError)return Resultado.Mal(loadError);
        }
        if(plan!=null&&await ReconcileTruckRooms(cn,tx,id,after,plan,user,ip,ct,before!=null&&DispatchTruckPlan.ChangedAllocationFields(before,after).Length==0) is {} roomError)return Resultado.Mal(roomError);
        if(plan!=null){if(before==null||DispatchTruckPlan.ChangedAllocationFields(before,after).Length>0||Number(before,"truckCount")!=Number(after,"truckCount"))await RefreshFleetAllocationLimits(cn,tx,id,null,ct);await RecalculatePlannedTotals(cn,tx,id,user,ct);}
        await SaveZones(cn,tx,id,before,after,user,ct);
        await Audit(cn,tx,"order",id,before,after,user,ip,ct,project:(long)projectId,order:id);await RegisterSites(cn,tx,after,"order",id,user,ip,ct);await AutoCompleteOrder(cn,tx,id,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Order saved with its own rate snapshot.",new{id});
    }
    public async Task<Resultado> SaveJob(long orderId,WorkspaceCommand req,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        if(req.Data["customerRateCard"]!=null||req.Data["vendorRateCard"]!=null)return Resultado.Mal("Rate cards are inherited from the saved order; edit job rates to override them.");
        var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@id",ct,("id",orderId))).OfType<JsonObject>().FirstOrDefault();if(order==null)return Resultado.Mal("Order not found.");
        var before=req.Id is >0?(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@id AND j.id_order=@o FOR UPDATE OF j",ct,("id",req.Id),("o",orderId))).OfType<JsonObject>().FirstOrDefault():null;
        if(req.Id is >0&&(before==null||Id(before,"revision")!=req.Revision))return Resultado.Mal("Job changed. Refresh before saving.");
        if(req.Data.Any(p=>new[]{"releasedAt","releasedBy","releaseVersion"}.Contains(p.Key)))return Resultado.Mal("Release metadata is server controlled. Use SEND.");
        if(before==null)before=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@o AND j.id_driver IS NULL AND j.data->>'status'='Unassigned' AND (j.data->>'vendorId' IS NULL OR j.data->>'vendorId'=(SELECT profile->>'vendorId' FROM dispatch.driver WHERE id_driver=@driver)) ORDER BY j.id_job LIMIT 1 FOR UPDATE OF j",ct,("o",orderId),("driver",Id(req.Data,"driverId")))).OfType<JsonObject>().FirstOrDefault();
        if(tenant?.VendorId is {} ownFleet&&(before==null||Number(before,"vendorId")!=ownFleet||req.Data.Count!=1||!req.Data.ContainsKey("driverId")))return Resultado.Mal("Only an existing job assigned to your Vendor Fleet can receive one of your drivers.");
        if(before!=null&&Number(before,"assignedCompanyId")>0)return Resultado.Mal(CompanyAssignedError);
        if(before!=null&&Number(before,"driverId")!=null&&Number(req.Data,"driverId")!=null&&Number(req.Data,"driverId")!=Number(before,"driverId"))return Resultado.Mal("Driver cannot be replaced on a recorded job. Cancel it and assign another driver.");
        if(before==null&&Text(order,"status")=="Cancelled")return Resultado.Mal("Cannot assign a cancelled order.");
        if(before==null&&order.ContainsKey("truckCount"))return Resultado.Mal("All planned rooms are assigned. Use + Job or Edit Trucks Count first.");
        var defaults=(JsonObject)order.DeepClone();defaults["status"]="Assigned";
        var after=Merge("job",before??defaults,req.Data);
        if(Text(after,"status")=="Unassigned"&&Number(after,"driverId")>0)after["status"]="Assigned";
        if(Text(after,"status")!=Text(before??defaults,"status")&&!(Text(before??defaults,"status")=="Unassigned"&&Text(after,"status")=="Assigned"))return Resultado.Mal("Use the audited status menu or SEND to change this job state.");
        if(before!=null&&(Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",Id(before)))>0)&&req.Data.Any(p=>new[]{"customerRate","vendorRate","driverRate","rateType","customerRateType","vendorRateType","driverRateType","material","pickup","delivery"}.Contains(p.Key)&&!JsonNode.DeepEquals(before[p.Key],p.Value)))return Resultado.Mal("Executed job rates and sites are historical. Create a new job or use a reviewed correction.");
        if(req.Data.ContainsKey("plannedLoads")||req.Data.ContainsKey("requestedLoads"))return Resultado.Mal("Planned loads are calculated by the server. Edit Quantity per Truck or authorize an additional load.");
        if(req.Data.ContainsKey("requestedQuantity")&&Text(after,"orderUnit")!=""){
            if(before!=null&&Text(after,"orderUnit")!="load"&&(Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",Id(before)))>0)&&Number(before,"requestedQuantity")!=Number(after,"requestedQuantity"))return Resultado.Mal("Executed physical quantities cannot be overwritten.");
            var calculation=DispatchTruckPlan.Calculate(new(){["truckCount"]=1,["quantityPerTruck"]=after["requestedQuantity"]?.DeepClone(),["truckCapacity"]=after["truckCapacity"]?.DeepClone(),["orderUnit"]=Text(after,"orderUnit"),["capacityUnit"]=Text(after,"capacityUnit")});
            if(calculation.Error!=null)return Resultado.Mal(calculation.Error);
            if(before!=null&&Number(before,"requestedQuantity")!=Number(after,"requestedQuantity")){
                var occupied=await Scalar(cn,tx,"SELECT GREATEST(count(*),COALESCE(max(load_no),0)) FROM dispatch.ticket WHERE id_job=@j AND status<>'Voided'",ct,("j",Id(before)));
                if(calculation.Plan!.LoadsPerTruck<occupied)return Resultado.Mal("The load target cannot be below the number or sequence of existing active tickets.");
            }
            after["plannedLoads"]=calculation.Plan!.LoadsPerTruck;after["requestedLoads"]=calculation.Plan.LoadsPerTruck;
        }
        if(before!=null&&Text(before,"status") is not ("Completed" or "Cancelled" or "Ended" or "Declined")&&DispatchTruckPlan.Released(before)&&Text(before,"startAt")==""&&new[]{"scheduledStart","requestedQuantity","running","material","pickup","delivery","customerRate","vendorRate","driverRate","truck","trailer"}.Any(k=>!JsonNode.DeepEquals(before[k],after[k]))){after["status"]="Assigned";after["releasedAt"]=null;after["releasedBy"]=null;}
        if(await ApplyDriverDirectoryDefaults(cn,tx,after,req.Data,before,ct) is {} directoryError)return Resultado.Mal(directoryError);
        if(Validate("job",after) is {} error)return Resultado.Mal(error);
        if(Text(order,"status")=="Cancelled"&&Text(after,"status")!="Cancelled")return Resultado.Mal("This order is cancelled. Reopen the order before updating active jobs.");
        if(before!=null&&new[]{"startAt","endAt","breakMinutes","phaseCode","phaseHours","customerRate","vendorRate","driverRate","rateType","customerRateType","vendorRateType","driverRateType","vendorRatePending","driverRatePending","status"}.Any(k=>k.EndsWith("RateType",StringComparison.Ordinal)?RateBasis(before,k[..^4])!=RateBasis(after,k[..^4]):k.EndsWith("RatePending",StringComparison.Ordinal)?Flag(before,k)!=Flag(after,k):!JsonNode.DeepEquals(before[k],after[k]))){after["workApproved"]=false;after["payableApproved"]=false;after["receivableApproved"]=false;}
        var driver=Id(after,"driverId");if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE id_driver=@d AND is_active",ct,("d",driver))==0)return Resultado.Mal("Select an active driver.");
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job WHERE id_order=@o AND id_driver=@d AND id_job<>@j AND data->>'status' NOT IN ('Cancelled','Completed','Declined','Ended')",ct,("o",orderId),("d",driver),("j",before==null?0:Id(before)))>0)return Resultado.Mal("This driver already has a job on this order.");
        if(await AssignmentConflict(cn,tx,order,after,before==null?0:Id(before),ct) is {} conflictError)return Resultado.Mal(conflictError);
        if(!Flag(after,"workApproved")&&(Flag(after,"payableApproved")||Flag(after,"receivableApproved")))return Resultado.Mal("Approve the job before approving payables or receivables.");
        if(Flag(after,"payableApproved")&&(Flag(after,"vendorRatePending")||Flag(after,"driverRatePending")))return Resultado.Mal("Confirm vendor and driver rates before approving payables.");
        if(Flag(after,"workApproved")&&HasHourlyRate(after)&&Hours(after)==null)return Resultado.Mal("Record verified working times before approving an hourly job.");
        if((Flag(after,"payableApproved")||Flag(after,"receivableApproved"))&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j AND status IN('Captured','Flagged')",ct,("j",req.Id??0))>0)return Resultado.Mal("Review all pending or flagged loads before approving billing.");
        var sql=before==null?"INSERT INTO dispatch.job(id_order,id_driver,token,data,created_by,updated_by) VALUES(@o,@d,@token,@data::jsonb,@u,@u) RETURNING id_job":
            "UPDATE dispatch.job SET id_driver=@d,data=@data::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@id RETURNING id_job";
        var id=await Scalar(cn,tx,sql,ct,("o",orderId),("d",driver),("token",Guid.NewGuid().ToString("N")),("data",after.ToJsonString()),("u",user),("id",before==null?0:Id(before)));
        if(before!=null&&Flag(before,"legacy"))await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status=@s WHERE id_order=@o",ct,("s",Text(after,"status")),("o",orderId));
        if(before!=null&&Number(after,"plannedLoads")!=Number(before,"plannedLoads")){
            await Execute(cn,tx,"DELETE FROM dispatch.planned_load WHERE id_job=@j AND id_ticket IS NULL",ct,("j",id));
            await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @j,n FROM generate_series(1,@n) n ON CONFLICT DO NOTHING",ct,("j",id),("n",(int)(Number(after,"plannedLoads")??0)));
        }
        if(tenant?.VendorId==null&&(Number(before??new(),"vendorId")!=Number(after,"vendorId")||Number(before??new(),"plannedLoads")!=Number(after,"plannedLoads")))await RefreshFleetAllocationLimits(cn,tx,orderId,new[]{(long)(Number(before??new(),"vendorId")??0),(long)(Number(after,"vendorId")??0)},ct);
        await RecalculatePlannedTotals(cn,tx,orderId,user,ct);
        await Audit(cn,tx,"job",id,before,after,user,ip,ct,project:(long?)Number(order,"projectId"),order:orderId,job:id);await AutoCompleteOrder(cn,tx,orderId,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Job saved.",new{id});
    }
    static async Task<string?> AssignmentConflict(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject order,JsonObject after,long jobId,CancellationToken ct)
    {
        var conflicts=await Rows(cn,tx,"SELECT (j.data||jsonb_build_object('id',j.id_job,'driverId',j.id_driver,'day',o.workspace_data->>'serviceDate','hours',o.workspace_data->'jobTimeHours','time',COALESCE(NULLIF(j.data->>'scheduledStart',''),NULLIF(o.workspace_data->>'scheduledStart',''),o.pickup_time,'')))::text FROM dispatch.job j JOIN dispatch.dispatch_order o ON o.id_order=j.id_order WHERE j.id_job<>@id AND o.status NOT IN ('Completed','Cancelled') AND j.data->>'status' NOT IN ('Declined','Completed','Cancelled','Ended') AND ((@driver::bigint>0 AND j.id_driver=@driver) OR (@truckId<>'' AND j.data->>'truckId'=@truckId) OR (@trailerId<>'' AND j.data->>'trailerId'=@trailerId) OR ((@truck<>'' AND lower(j.data->>'truck')=lower(@truck) OR @trailer<>'' AND lower(j.data->>'trailer')=lower(@trailer)) AND COALESCE(j.data->>'vendor','')=@vendor))",ct,("id",jobId),("driver",Id(after,"driverId")),("truck",Text(after,"truck")),("trailer",Text(after,"trailer")),("truckId",Text(after,"truckId")),("trailerId",Text(after,"trailerId")),("vendor",Text(after,"vendor")));
        DateTime Start(string date,string time)=>DateTime.TryParse(date+"T"+(time==""?"00:00":time),System.Globalization.CultureInfo.InvariantCulture,out var at)?at:DateTime.MinValue;
        var time=Text(after,"scheduledStart");if(time=="")time=Text(order,"scheduledStart");var from=Start(Text(order,"serviceDate"),time);
        DateTime Until(DateTime start,JsonObject row,decimal? hours)=>start==DateTime.MinValue?start:(Text(row,"startAt")!=""||Text(row,"status") is "In progress" or "In Transit" or "Paused")&&Text(row,"endAt")==""?DateTime.MaxValue:hours is >0?start.AddHours((double)hours.Value):Flag(row,"running")?start.AddHours(24):start.Date.AddDays(1);
        var until=Until(from,after,Number(order,"jobTimeHours"));
        foreach(var conflict in conflicts.OfType<JsonObject>()){
            var other=Start(Text(conflict,"day"),Text(conflict,"time"));var otherUntil=Until(other,conflict,Number(conflict,"hours"));
            if(from==DateTime.MinValue||other==DateTime.MinValue||from<otherUntil&&other<until)return $"Driver, truck or trailer overlaps another assignment scheduled for {Text(conflict,"day")} {Text(conflict,"time")}. Complete or unassign that work, or adjust its schedule before assigning.";
        }
        var equipment=await ReadEquipment(cn,tx,ct);
        foreach(var key in new[]{"truck","trailer"})if(Text(after,key)!=""){
            var registered=equipment.OfType<JsonObject>().FirstOrDefault(e=>Text(e,"number").Equals(Text(after,key),StringComparison.OrdinalIgnoreCase)&&(Number(after,key+"Id")==Id(e)||Number(after,key+"Id")==null&&Text(e,"vendorName")==Text(after,"vendor")));
            if(registered!=null&&(Text(registered,"status")!="Active"||key=="truck"&&DispatchEquipment.Kind(registered)!="Truck"||key=="trailer"&&DispatchEquipment.Kind(registered)!="Trailer"))return "Select active, compatible Dispatch equipment.";
        }
        return null;
    }
    static async Task Audit(NpgsqlConnection cn,NpgsqlTransaction tx,string entity,long id,JsonObject? before,JsonObject? after,string user,string? ip,CancellationToken ct,long? project=null,long? order=null,long? job=null)
    {
        if(entity is "project" or "order" or "job"){if(before!=null)before=Merge(entity,before,new JsonObject());if(after!=null)after=Merge(entity,after,new JsonObject());}
        if(entity=="project"){var code="PROJ-"+id.ToString("D6");if(before!=null)before["code"]=code;if(after!=null)after["code"]=code;}
        var detail=new JsonObject{["before"]=before?.DeepClone(),["after"]=after?.DeepClone()};
        if(entity=="job")await SyncFleetDispatch(cn,tx,id,after,ct);
        await Execute(cn,tx,"INSERT INTO dispatch.change_log(entity,entity_id,action,detail,username,ip,project_id,order_id,job_id,created_at) VALUES(@e,@id,@a,@detail,@u,@ip,@p,@o,@j,clock_timestamp())",ct,
            ("e","workspace_"+entity),("id",id),("a",after==null?"delete":before==null?"create":"update"),("detail",detail.ToJsonString()),("u",user),("ip",ip),("p",project),("o",order),("j",job));
    }
    public async Task<JsonArray> Timeline(long? project,long? order,long? job,CancellationToken ct,bool projectOnly=false)
    {
        await using var cn=await Open(ct);
        return await Rows(cn,null,"SELECT to_jsonb(l)::text FROM dispatch.change_log l WHERE (@p::bigint IS NULL OR project_id=@p) AND (@o::bigint IS NULL OR order_id=@o OR entity='order' AND entity_id=@o) AND (@j::bigint IS NULL OR job_id=@j) AND (NOT @only OR entity IN('workspace_project','workspace_project_attachment','workspace_project_email')) ORDER BY id DESC LIMIT 1000",ct,("p",project),("o",order),("j",job),("only",projectOnly));
    }
    public async Task<long> Revision(CancellationToken ct){await using var cn=await Open(ct);return await Scalar(cn,null,"SELECT COALESCE((SELECT max(id) FROM dispatch.change_log),0)+COALESCE((SELECT max(id_location) FROM dispatch.location),0)",ct);}

    // Existing mobile/SMS workflows must invalidate approvals when their shared tickets change.
    internal static async Task InvalidateLegacyTicket(NpgsqlConnection cn,NpgsqlTransaction tx,long ticket,string user,string? ip,CancellationToken ct)
    {
        await using(var exists=Command(cn,tx,"SELECT to_regclass('dispatch.job') IS NOT NULL")){if(await exists.ExecuteScalarAsync(ct) is not true)return;}
        await using var command=Command(cn,tx,"SELECT id_job FROM dispatch.ticket WHERE id_ticket=@t",("t",ticket));
        var value=await command.ExecuteScalarAsync(ct);await Execute(cn,tx,"UPDATE dispatch.ticket SET revision=revision+1,review_data=review_data-'verifiedBy'-'verifiedAt' WHERE id_ticket=@t",ct,("t",ticket));if(value is long job)await Invalidate(cn,tx,job,user,ip,ct);
    }
}
