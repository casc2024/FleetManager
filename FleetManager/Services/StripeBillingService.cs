using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public sealed class BillingUnavailableException(string message):Exception(message);

public sealed class StripeBillingService
{
    readonly string connection,key,webhook,price,installation,baseUrl,planInterval;
    readonly decimal planAmount;
    readonly int planIntervalCount;
    readonly IHttpClientFactory factory;
    public StripeBillingService(IConfiguration cfg,IHttpClientFactory factory){
        this.factory=factory;connection=FlotaRepositorioPostgres.ConstruirCadenaConexion(cfg);
        string V(string env,string name)=>Environment.GetEnvironmentVariable(env)??cfg["Stripe:"+name]??"";
        key=V("STRIPE_SECRET_KEY","SecretKey");webhook=V("STRIPE_WEBHOOK_SECRET","WebhookSecret");price=V("STRIPE_PRICE_ID","PriceId");installation=V("STRIPE_INSTALLATION_ID","InstallationId");baseUrl=V("STRIPE_PUBLIC_BASE_URL","PublicBaseUrl").TrimEnd('/');
        var amount=V("STRIPE_AMOUNT","Amount");var interval=V("STRIPE_INTERVAL","Interval");var count=V("STRIPE_INTERVAL_COUNT","IntervalCount");
        planAmount=amount==""?500:decimal.TryParse(amount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var a)?a:0;
        planInterval=interval==""?"month":interval;
        planIntervalCount=count==""?1:int.TryParse(count,NumberStyles.None,CultureInfo.InvariantCulture,out var n)?n:0;

    }
    public bool Configured=>planAmount>0&&planAmount<=999999.99m&&decimal.Round(planAmount,2)==planAmount&&planInterval is ("day" or "week" or "month" or "year")&&planIntervalCount is >=1 and <=365&&(key.StartsWith("sk_test_")||key.StartsWith("sk_live_")||key.StartsWith("rk_test_")||key.StartsWith("rk_live_"))&&webhook.StartsWith("whsec_")&&price.StartsWith("price_")&&installation.Length is >=8 and <=100&&installation.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')&&Uri.TryCreate(baseUrl,UriKind.Absolute,out var u)&&(u.Scheme=="https"||(!Live&&u.Scheme=="http"&&u.IsLoopback))&&u.UserInfo==""&&u.AbsolutePath=="/"&&u.Query==""&&u.Fragment=="";
    bool Live=>key.StartsWith("sk_live_")||key.StartsWith("rk_live_");
    static bool Closed(string status)=>status is "inactive" or "canceled" or "incomplete_expired";
    void Require(){if(!Configured)throw new BillingUnavailableException("Stripe billing is not configured on this server. Contact the service administrator.");}
    const string Schema="""
        CREATE TABLE IF NOT EXISTS dispatch.service_subscription(id integer PRIMARY KEY CHECK(id IN (1,2)),data jsonb NOT NULL,updated_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS dispatch.service_billing_event(event_id text PRIMARY KEY,kind text NOT NULL,processed_at timestamptz NOT NULL DEFAULT now());
        """;
    static async Task Exec(NpgsqlConnection cn,NpgsqlTransaction tx,string sql,params (string,object?)[] args){await using var c=new NpgsqlCommand(sql,cn,tx);foreach(var (k,v) in args)c.Parameters.AddWithValue(k,v??DBNull.Value);await c.ExecuteNonQueryAsync();}
    async Task<JsonObject> Use(Func<NpgsqlConnection,NpgsqlTransaction,JsonObject,CancellationToken,Task<JsonObject>> action,CancellationToken ct){
        await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);await using var tx=await cn.BeginTransactionAsync(ct);
        await Exec(cn,tx,"SELECT pg_advisory_xact_lock(450600)");await Exec(cn,tx,Schema);
        await Exec(cn,tx,"INSERT INTO dispatch.service_subscription(id,data) VALUES(@mode,@d::jsonb) ON CONFLICT DO NOTHING",("mode",Live?2:1),("d",new JsonObject{["status"]="inactive",["generation"]=Guid.NewGuid().ToString("N")}.ToJsonString()));
        await using var read=new NpgsqlCommand("SELECT data::text FROM dispatch.service_subscription WHERE id=@mode FOR UPDATE",cn,tx);read.Parameters.AddWithValue("mode",Live?2:1);var row=JsonNode.Parse((string)(await read.ExecuteScalarAsync(ct))!)!.AsObject();
        var result=await action(cn,tx,row,ct);await tx.CommitAsync(ct);return result;
    }
    async Task Save(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject row,string actor){
        row["updatedAt"]=DateTimeOffset.UtcNow.ToString("O");row["updatedBy"]=actor;
        await Exec(cn,tx,"UPDATE dispatch.service_subscription SET data=@d::jsonb,updated_at=now() WHERE id=@mode",("mode",Live?2:1),("d",row.ToJsonString()));
    }
    JsonObject View(JsonObject row)=>new(){["configured"]=Configured,["amount"]=planAmount,["currency"]="USD",["interval"]=planInterval,["intervalCount"]=planIntervalCount,["testMode"]=!Live,["status"]=Text(row,"status") is {Length:>0} s?s:"inactive",["periodEnd"]=row["periodEnd"]?.DeepClone(),["cancelAtPeriodEnd"]=Flag(row,"cancelAtPeriodEnd"),["cancelAt"]=row["cancelAt"]?.DeepClone(),["endedAt"]=row["endedAt"]?.DeepClone(),["cancellationScheduled"]=Text(row,"status")!="canceled"&&(Flag(row,"cancelAtPeriodEnd")||Text(row,"cancelAt")!=""),["updatedAt"]=row["updatedAt"]?.DeepClone(),["canSubscribe"]=Configured&&(Closed(Text(row,"status"))||Text(row,"status")=="checkout_pending"),["canManage"]=Configured&&Text(row,"customer")!="",["canCancel"]=Configured&&Cancellable(row)};
    public Task<JsonObject> Status(CancellationToken ct)=>!Configured?Task.FromResult(View(new(){["status"]="not_configured"})):Use((_,_,r,_)=>Task.FromResult(View(r)),ct);
    static string Id(JsonNode? node)=>node is JsonObject o?Text(o,"id"):node?.ToString()??"";
    static string SafeId(string value){if(value.Length is <3 or >200||value.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_'))throw new BillingUnavailableException("Stripe returned an invalid identifier.");return Uri.EscapeDataString(value);}
    async Task<JsonObject> Stripe(string path,CancellationToken ct,Dictionary<string,string>? form=null,string? idempotency=null){
        using var request=new HttpRequestMessage(form==null?HttpMethod.Get:HttpMethod.Post,"https://api.stripe.com/v1/"+path);request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);request.Headers.Add("Stripe-Version","2026-11-18.endive");
        if(idempotency!=null)request.Headers.Add("Idempotency-Key",idempotency);if(form!=null)request.Content=new FormUrlEncodedContent(form);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(12));
        HttpResponseMessage response;
        try{response=await factory.CreateClient("StripeBilling").SendAsync(request,timeout.Token);}catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new BillingUnavailableException("Stripe timed out. Refresh the subscription status before retrying checkout.");}
        using var responseScope=response;
        if(!response.IsSuccessStatusCode)throw new BillingUnavailableException("Stripe could not complete the request. Check billing configuration or retry shortly.");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token))?.AsObject()??throw new BillingUnavailableException("Stripe returned an invalid response.");
    }
    public static bool ValidPrice(JsonObject p,decimal amount=500,string interval="month",int intervalCount=1)=>Flag(p,"active")&&Number(p,"unit_amount")==amount*100&&Text(p,"currency")=="usd"&&Text(p,"type")=="recurring"&&p["recurring"] is JsonObject r&&Text(r,"interval")==interval&&Number(r,"interval_count")==intervalCount;
    static string Hosted(JsonObject value,string host){var url=Text(value,"url");if(!Uri.TryCreate(url,UriKind.Absolute,out var u)||u.Scheme!="https"||u.Host!=host||u.UserInfo!=""||!u.IsDefaultPort)throw new BillingUnavailableException("Stripe did not return a secure payment page.");return url;}
    async Task<bool> Apply(JsonObject state,JsonObject sub,CancellationToken ct){
        if(sub["metadata"] is not JsonObject metadata||Text(metadata,"tervox_installation")!=installation)return false;
        if(Flag(sub,"livemode")!=Live)return false;
        var customer=Id(sub["customer"]);if(Text(state,"customer")!=""&&Text(state,"customer")!=customer)return false;
        var items=sub["items"]?["data"] as JsonArray;if(items?.Count!=1||items[0] is not JsonObject item||Id(item["price"])!=price||Number(item,"quantity")!=1)return false;
        if(Text(state,"subscription")!=""&&Text(state,"subscription")!=Text(sub,"id")){
            var existing=await Stripe("subscriptions/"+SafeId(Text(state,"subscription")),ct);if(!Closed(Text(existing,"status")))return false;
        }
        state["customer"]=customer;state["subscription"]=Text(sub,"id");state["status"]=Text(sub,"status");state["cancelAtPeriodEnd"]=Flag(sub,"cancel_at_period_end");
        foreach(var (target,source) in new[]{("cancelAt","cancel_at"),("endedAt","ended_at")}){
            var stamp=Number(sub,source);state[target]=stamp is >0?DateTimeOffset.FromUnixTimeSeconds((long)stamp.Value).ToString("O"):null;
        }
        var period=Number(sub,"current_period_end")??Number(item,"current_period_end");state["periodEnd"]=period is >0?DateTimeOffset.FromUnixTimeSeconds((long)period.Value).ToString("O"):null;return true;
    }
    async Task Refresh(JsonObject row,CancellationToken ct){
        if(Text(row,"subscription")!="")await Apply(row,await Stripe("subscriptions/"+SafeId(Text(row,"subscription")),ct),ct);
        if(Text(row,"checkout")!=""){
            var session=await Stripe("checkout/sessions/"+SafeId(Text(row,"checkout")),ct);
            if(Text(session,"status")=="complete"&&Id(session["subscription"])!="")await Apply(row,await Stripe("subscriptions/"+SafeId(Id(session["subscription"])),ct),ct);
            else if(Text(session,"status")=="open"&&(Closed(Text(row,"status"))||Text(row,"status")=="incomplete"))row["status"]="checkout_pending";
            else if(Text(session,"status")=="expired"&&Text(row,"status")=="checkout_pending"){row["status"]="inactive";row["checkout"]=null;row["generation"]=Guid.NewGuid().ToString("N");}
        }
        if(Text(row,"customer")!=""&&(Closed(Text(row,"status"))||Text(row,"subscription")=="")){
            var list=await Stripe("subscriptions?customer="+SafeId(Text(row,"customer"))+"&status=all&limit=100",ct);
            if(Flag(list,"has_more"))throw new BillingUnavailableException("Contact the service administrator to reconcile this Stripe customer before subscribing.");
            foreach(var sub in (list["data"] as JsonArray??new()).OfType<JsonObject>().Where(s=>!Closed(Text(s,"status"))))await Apply(row,sub,ct);
        }
    }
    public async Task<JsonObject> Sync(string actor,CancellationToken ct){Require();return await Use(async(cn,tx,row,token)=>{await Refresh(row,token);await Save(cn,tx,row,actor);return View(row);},ct);}
    public async Task<JsonObject> Checkout(string actor,CancellationToken ct){
        Require();await Status(ct); // Persist the retry generation before any remote side effects.
        await Use(async(cn,tx,row,token)=>{
            if(Text(row,"customer")==""){
                var customer=await Stripe("customers",token,new(){["metadata[tervox_installation]"]=installation},installation+":customer");row["customer"]=Text(customer,"id");await Save(cn,tx,row,actor);
            }
            await Refresh(row,token);
            if(Closed(Text(row,"status"))&&(Text(row,"checkout")!=""||Text(row,"subscription")!=Text(row,"checkoutCycleSubscription"))){row["generation"]=Guid.NewGuid().ToString("N");row["checkout"]=null;row["checkoutCycleSubscription"]=Text(row,"subscription");await Save(cn,tx,row,actor);}
            return row;
        },ct);
        return await Use(async(cn,tx,row,token)=>{
            await Refresh(row,token);
            if(!Closed(Text(row,"status"))&&Text(row,"status")!="checkout_pending")throw new BillingUnavailableException("This installation already has a subscription. Use Manage subscription to update its payment method or cancel it.");
            if(Text(row,"checkout")!=""&&Text(row,"status")=="checkout_pending"&&Text(row,"checkoutPrice")!=price){
                await Stripe("checkout/sessions/"+SafeId(Text(row,"checkout"))+"/expire",token,new());
                row["checkout"]=null;row["status"]="inactive";row["generation"]=Guid.NewGuid().ToString("N");await Save(cn,tx,row,actor);
            }
            if(Text(row,"checkout")!=""&&Text(row,"status")=="checkout_pending")return new JsonObject{["url"]=Hosted(await Stripe("checkout/sessions/"+SafeId(Text(row,"checkout")),token),"checkout.stripe.com")};
            var configuredPrice=await Stripe("prices/"+SafeId(price),token);if(!ValidPrice(configuredPrice,planAmount,planInterval,planIntervalCount)||Flag(configuredPrice,"livemode")!=Live)throw new BillingUnavailableException("The Stripe price must match the configured USD amount, recurring interval and interval count (quantity 1).");
            var session=await Stripe("checkout/sessions",token,new(){["mode"]="subscription",["allowed_payment_method_types[0]"]="card",["customer"]=Text(row,"customer"),["client_reference_id"]=installation,["line_items[0][price]"]=price,["line_items[0][quantity]"]="1",["subscription_data[metadata][tervox_installation]"]=installation,["metadata[tervox_installation]"]=installation,["success_url"]=baseUrl+"/dispatch?settings=billing&stripe=success",["cancel_url"]=baseUrl+"/dispatch?settings=billing&stripe=cancel"},installation+":checkout-v2:"+Text(row,"generation"));
            var url=Hosted(session,"checkout.stripe.com");row["checkout"]=Text(session,"id");row["checkoutPrice"]=price;row["status"]="checkout_pending";await Save(cn,tx,row,actor);return new JsonObject{["url"]=url};
        },ct);
    }
    static bool Cancellable(JsonObject row)=>Text(row,"customer")!=""&&Text(row,"subscription")!=""&&!Closed(Text(row,"status"))&&Text(row,"status")!="checkout_pending"&&!Flag(row,"cancelAtPeriodEnd")&&Text(row,"cancelAt")=="";
    public async Task<JsonObject> CancelPortal(string actor,CancellationToken ct){Require();return await Use(async(cn,tx,row,token)=>{
        await Refresh(row,token);
        if(!Cancellable(row))throw new BillingUnavailableException(Flag(row,"cancelAtPeriodEnd")?"Cancellation is already scheduled. Refresh payment status to see its effective date.":"There is no current subscription to cancel. Refresh payment status.");
        await Save(cn,tx,row,actor);
        var session=await Stripe("billing_portal/sessions",token,new(){["customer"]=Text(row,"customer"),["return_url"]=baseUrl+"/dispatch?settings=billing",["flow_data[type]"]="subscription_cancel",["flow_data[subscription_cancel][subscription]"]=Text(row,"subscription"),["flow_data[after_completion][type]"]="redirect",["flow_data[after_completion][redirect][return_url]"]=baseUrl+"/dispatch?settings=billing"});
        return new JsonObject{["url"]=Hosted(session,"billing.stripe.com")};
    },ct);}
    public async Task<JsonObject> Portal(string actor,CancellationToken ct){Require();return await Use(async(_,_,row,token)=>{
        if(Text(row,"customer")=="")throw new BillingUnavailableException("Subscribe before opening the billing portal.");
        var session=await Stripe("billing_portal/sessions",token,new(){["customer"]=Text(row,"customer"),["return_url"]=baseUrl+"/dispatch?settings=billing"});return new JsonObject{["url"]=Hosted(session,"billing.stripe.com")};
    },ct);}
    public static bool VerifySignature(byte[] body,string signature,string secret,DateTimeOffset now){
        var parts=signature.Split(',').Select(p=>p.Split('=',2)).Where(p=>p.Length==2).ToArray();var stamps=parts.Where(p=>p[0]=="t").ToArray();if(stamps.Length!=1||!long.TryParse(stamps[0][1],out var stamp)||(stamp<now.ToUnixTimeSeconds()-300||stamp>now.ToUnixTimeSeconds()+300))return false;
        var prefix=Encoding.UTF8.GetBytes(stamp.ToString(CultureInfo.InvariantCulture)+".");var payload=new byte[prefix.Length+body.Length];prefix.CopyTo(payload,0);body.CopyTo(payload,prefix.Length);var expected=HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),payload);
        foreach(var part in parts.Where(p=>p[0]=="v1")){try{if(CryptographicOperations.FixedTimeEquals(expected,Convert.FromHexString(part[1])))return true;}catch(FormatException){}}
        return false;
    }
    public async Task Webhook(byte[] body,string signature,CancellationToken ct){
        Require();if(!VerifySignature(body,signature,webhook,DateTimeOffset.UtcNow))throw new UnauthorizedAccessException();
        var e=JsonNode.Parse(body)?.AsObject()??throw new System.Text.Json.JsonException();var kind=Text(e,"type");var eventId=Text(e,"id");if(!eventId.StartsWith("evt_")||Flag(e,"livemode")!=Live)return;
        if(!new[]{"checkout.session.completed","customer.subscription.created","customer.subscription.updated","customer.subscription.deleted","invoice.paid","invoice.payment_failed"}.Contains(kind))return;
        await Use(async(cn,tx,row,token)=>{
            await using var seen=new NpgsqlCommand("SELECT count(*) FROM dispatch.service_billing_event WHERE event_id=@id",cn,tx);seen.Parameters.AddWithValue("id",eventId);if(Convert.ToInt64(await seen.ExecuteScalarAsync(token))>0)return row;
            var obj=e["data"]?["object"] as JsonObject??throw new System.Text.Json.JsonException();string subId;
            if(kind=="checkout.session.completed"){
                var session=await Stripe("checkout/sessions/"+SafeId(Text(obj,"id")),token);if(Text(session,"client_reference_id")!=installation)return row;subId=Id(session["subscription"]);
            }else if(kind.StartsWith("invoice.")){
                var invoice=await Stripe("invoices/"+SafeId(Text(obj,"id")),token);subId=Id(invoice["subscription"]) is {Length:>0} legacy?legacy:Id(invoice["parent"]?["subscription_details"]?["subscription"]);
            }else subId=Text(obj,"id");
            if(subId=="")return row;
            if(await Apply(row,await Stripe("subscriptions/"+SafeId(subId),token),token))await Save(cn,tx,row,"stripe:webhook");
            await Exec(cn,tx,"INSERT INTO dispatch.service_billing_event(event_id,kind) VALUES(@id,@kind) ON CONFLICT DO NOTHING",("id",eventId),("kind",kind));return row;
        },ct);
    }
}
