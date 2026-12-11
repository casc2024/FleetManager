using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Npgsql;

namespace FleetManager.Services;

/// <summary>Durable per-device cursor over Dispatch's transactional audit log.
/// No dependency on the security/user schema; disabled unless explicitly configured.</summary>
public sealed class DispatchPushWorker(IConfiguration config, ILogger<DispatchPushWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue<bool>("DispatchPush:Enabled")) return;
        FirebaseApp? app = null;
        try
        {
            var project = config["DispatchPush:ProjectId"];
            if (string.IsNullOrWhiteSpace(project)) throw new InvalidOperationException("DispatchPush:ProjectId is required.");
            app = FirebaseApp.Create(new AppOptions { ProjectId = project,
                Credential = await GoogleCredential.GetApplicationDefaultAsync(stoppingToken) }, "strata-dispatch");
            var messaging = FirebaseMessaging.GetMessaging(app);
            while (!stoppingToken.IsCancellationRequested)
            {
                try { for (var i = 0; i < 100 && await DeliverAssignmentOne((m,token) => messaging.SendAsync(m,token), stoppingToken); i++) { } }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception e) { log.LogWarning("Dispatch push cycle failed ({Type}). Check migration/configuration; credentials and device tokens are not logged.",e.GetType().Name); }
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception e) { log.LogError("Dispatch push unavailable ({Type}). Configure Firebase application credentials and restart.", e.GetType().Name); }
        finally { app?.Delete(); }
    }

    public async Task<bool> DeliverAssignmentOne(Func<Message,CancellationToken,Task> send,CancellationToken ct)
    {
        await using var cn=new NpgsqlConnection(FlotaRepositorioPostgres.ConstruirCadenaConexion(config));await cn.OpenAsync(ct);
        await using var tx=await cn.BeginTransactionAsync(ct);
        await using(var seed=new NpgsqlCommand("""
          INSERT INTO dispatch.driver_assignment_delivery(id_event,id_device)
          SELECT e.id_event,d.id_device FROM dispatch.driver_assignment_event e
          JOIN dispatch.driver_device d ON d.id_driver=e.id_driver AND d.revoked_at IS NULL AND d.registration_token IS NOT NULL
          JOIN dispatch.driver r ON r.id_driver=d.id_driver AND r.is_active
          JOIN dispatch.job j ON j.id_job=e.id_job AND j.id_driver=e.id_driver
          JOIN dispatch.dispatch_order o ON o.id_order=j.id_order
          WHERE j.data->>'status'='Sent' AND e.revision=COALESCE((j.data->>'releaseVersion')::integer,0) AND o.status<>'Cancelled'
          ON CONFLICT DO NOTHING
          """,cn,tx))await seed.ExecuteNonQueryAsync(ct);
        long eventId,job;Guid device;string target;
        await using(var select=new NpgsqlCommand("""
          SELECT q.id_event,q.id_device,e.id_job,d.registration_token
          FROM dispatch.driver_assignment_delivery q JOIN dispatch.driver_assignment_event e USING(id_event)
          JOIN dispatch.driver_device d ON d.id_device=q.id_device AND d.id_driver=e.id_driver
          JOIN dispatch.driver r ON r.id_driver=d.id_driver AND r.is_active
          JOIN dispatch.job j ON j.id_job=e.id_job AND j.id_driver=e.id_driver
          JOIN dispatch.dispatch_order o ON o.id_order=j.id_order
          WHERE q.delivered_at IS NULL AND q.next_attempt_at<=now() AND d.revoked_at IS NULL
            AND d.registration_token IS NOT NULL AND j.data->>'status'='Sent' AND e.revision=COALESCE((j.data->>'releaseVersion')::integer,0) AND o.status<>'Cancelled'
          ORDER BY q.next_attempt_at,q.id_event FOR UPDATE OF q,d SKIP LOCKED LIMIT 1
          """,cn,tx))
        await using(var rd=await select.ExecuteReaderAsync(ct))
        {if(!await rd.ReadAsync(ct)){await rd.DisposeAsync();await tx.CommitAsync(ct);return false;}eventId=rd.GetInt64(0);device=rd.GetGuid(1);job=rd.GetInt64(2);target=rd.GetString(3);}
        var success=false;var expired=false;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await send(new Message{
                Fid=target,Notification=new Notification{Title="Nuevo trabajo asignado",Body="Dispatch te asignó un trabajo. Abre STRATA Driver para revisarlo y responder."},
                Data=new Dictionary<string,string>{{"type","job_assigned"},{"deviceId",device.ToString()},{"jobId",job.ToString(System.Globalization.CultureInfo.InvariantCulture)},{"eventId",$"assignment:{eventId}"}},
                Android=new AndroidConfig{Priority=Priority.High,CollapseKey=$"assignment-{job}",Notification=new AndroidNotification{ChannelId="strata_dispatch",Icon="ic_strata_notification",Tag=$"assignment-{job}",Visibility=NotificationVisibility.PRIVATE}},
                Apns=new ApnsConfig{Headers=new Dictionary<string,string>{{"apns-push-type","alert"},{"apns-priority","10"},{"apns-collapse-id",$"assignment-{job}"}},Aps=new Aps{Sound="default"}}
            },timeout.Token);success=true;
        }
        catch(FirebaseMessagingException e)when(e.MessagingErrorCode==MessagingErrorCode.Unregistered){expired=true;}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
        catch(Exception e)when(e is not OperationCanceledException){log.LogWarning("Assignment notification deferred ({Type}).",e.GetType().Name);}
        await using(var update=new NpgsqlCommand("""
          UPDATE dispatch.driver_assignment_delivery SET delivered_at=CASE WHEN @sent THEN now() ELSE NULL END,
          attempts=LEAST(attempts+1,10),next_attempt_at=now()+interval '1 minute'*LEAST(60,power(2,attempts)::int)
          WHERE id_event=@event AND id_device=@device
          """,cn,tx))
        {update.Parameters.AddWithValue("sent",success);update.Parameters.AddWithValue("event",eventId);update.Parameters.AddWithValue("device",device);await update.ExecuteNonQueryAsync(ct);}
        if(expired){await using var disable=new NpgsqlCommand("UPDATE dispatch.driver_device SET registration_token=NULL WHERE id_device=@id",cn,tx);disable.Parameters.AddWithValue("id",device);await disable.ExecuteNonQueryAsync(ct);}
        await tx.CommitAsync(ct);return true;
    }

    public async Task<bool> DeliverOne(Func<Message,CancellationToken,Task> send, CancellationToken ct)
    {
        await using var cn = new NpgsqlConnection(FlotaRepositorioPostgres.ConstruirCadenaConexion(config));
        await cn.OpenAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        long subscription, job, cursor; string token, session;
        // Row leases prevent multiple server instances sending the same device concurrently.
        await using (var cmd = new NpgsqlCommand("""
            SELECT s.id_subscription,s.id_job,s.last_change_id,s.registration_token,s.session_id
            FROM dispatch.mobile_push_subscription s JOIN dispatch.job j ON j.id_job=s.id_job
            WHERE NOT s.disabled AND s.next_attempt_at<=now() AND s.updated_at>now()-interval '30 days'
              AND j.token IS NOT NULL AND j.data->>'status' NOT IN ('Unassigned','Assigned','Declined','Cancelled')
            ORDER BY s.next_attempt_at,s.id_subscription FOR UPDATE OF s SKIP LOCKED LIMIT 1
            """,cn,tx))
        await using (var rd = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await rd.ReadAsync(ct)) return false;
            subscription=rd.GetInt64(0);job=rd.GetInt64(1);cursor=rd.GetInt64(2);token=rd.GetString(3);session=rd.GetString(4);
        }
        long latest;
        await using (var cmd = new NpgsqlCommand("""
            SELECT COALESCE(max(c.id),0) FROM dispatch.change_log c JOIN dispatch.job j ON j.id_job=@job
            WHERE c.id>@cursor AND (c.job_id=j.id_job OR c.job_id IS NULL AND c.order_id=j.id_order)
              AND c.entity IN ('workspace_message','workspace_order','workspace_job','workspace_ticket')
              AND c.username NOT LIKE 'driver%'
            """,cn,tx))
        {
            cmd.Parameters.AddWithValue("job",job);cmd.Parameters.AddWithValue("cursor",cursor);
            latest=Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }
        var disabled=false; var succeeded=latest==0;
        if (latest>0)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await send(new Message {
                    Fid=token,
                    Notification=new Notification {Title="STRATA Driver",Body="Tienes una novedad de Dispatch. Abre la app para revisarla."},
                    Data=new Dictionary<string,string>{{"sessionId",session},{"eventId",$"push:{subscription}:{latest}"}},
                    Android=new AndroidConfig {Priority=Priority.High,CollapseKey=$"strata-{job}",
                        Notification=new AndroidNotification {ChannelId="strata_dispatch",Icon="ic_strata_notification",Tag=$"strata-{job}",Visibility=NotificationVisibility.PRIVATE}},
                    Apns=new ApnsConfig {Headers=new Dictionary<string,string>{{"apns-collapse-id",$"strata-{job}"},{"apns-push-type","alert"},{"apns-priority","10"}},Aps=new Aps {Sound="default"}}
                },timeout.Token);
                succeeded=true;
            }
            catch (FirebaseMessagingException e) when (e.MessagingErrorCode==MessagingErrorCode.Unregistered) { disabled=true; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (FirebaseMessagingException e) { log.LogWarning("FCM delivery deferred ({Code}); no device tokens logged.",e.MessagingErrorCode); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Push deferred ({Type}).",e.GetType().Name); }
        }
        await using (var cmd = new NpgsqlCommand("""
            UPDATE dispatch.mobile_push_subscription SET last_change_id=CASE WHEN @success AND @latest>0 THEN @latest ELSE last_change_id END,
            disabled=@disabled,failure_count=CASE WHEN @success THEN 0 ELSE LEAST(failure_count+1,10) END,
            next_attempt_at=now()+CASE WHEN @success THEN interval '30 seconds' ELSE interval '1 minute'*LEAST(60,power(2,failure_count)::int) END
            WHERE id_subscription=@id
            """,cn,tx))
        {
            cmd.Parameters.AddWithValue("success",succeeded);cmd.Parameters.AddWithValue("latest",latest);
            cmd.Parameters.AddWithValue("disabled",disabled);cmd.Parameters.AddWithValue("id",subscription);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);return true;
    }
}
