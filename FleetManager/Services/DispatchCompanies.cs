using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    // These two methods are exposed exclusively to database-verified installation administrators.
    public async Task<JsonArray> Companies(CancellationToken ct){await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);return await Rows(cn,null,"SELECT jsonb_build_object('id',company_id,'name',name,'slug',slug,'status',status)::text FROM dispatch.company ORDER BY name",ct);}
    public async Task<Resultado> CreateCompany(string name,string slug,string actor,CancellationToken ct){
        name=name.Trim();slug=slug.Trim().ToLowerInvariant();if(name.Length is <2 or >120||name.Any(char.IsControl)||!Regex.IsMatch(slug,"^[a-z0-9][a-z0-9-]{2,59}$"))return Resultado.Mal("Enter a company name and a unique 3–60 character code using lowercase letters, numbers and hyphens.");
        await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);await using var tx=await cn.BeginTransactionAsync(ct);
        var id=await Scalar(cn,tx,"INSERT INTO dispatch.company(name,slug) VALUES(@name,@slug) RETURNING company_id",ct,("name",name),("slug",slug));
        await Execute(cn,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",id.ToString()));
        await Audit(cn,tx,"company",1,null,new(){["company"]=name,["timezone"]="America/Chicago"},actor,null,ct);
        await tx.CommitAsync(ct);return Resultado.Bien("Company created. Switch to it and create its Company Admin.",new{id});
    }
    public async Task<JsonArray> Connections(CancellationToken ct){
        await using var cn=await Open(ct);var company=await Scalar(cn,null,"SELECT current_setting('app.company_id')::bigint",ct);
        // Explicit, limited projection across companies; requires mutual approval to expose equipment.
        await using var owner=new NpgsqlConnection(connection);await owner.OpenAsync(ct);
        return await Rows(owner,null,"SELECT jsonb_build_object('code',c.slug,'name',c.name,'approved',a.company_id IS NOT NULL,'mutual',a.company_id IS NOT NULL AND b.company_id IS NOT NULL)::text FROM dispatch.company c LEFT JOIN dispatch.company_connection a ON a.company_id=@c AND a.connected_company_id=c.company_id LEFT JOIN dispatch.company_connection b ON b.company_id=c.company_id AND b.connected_company_id=@c WHERE c.status='Active' AND (a.company_id IS NOT NULL OR b.company_id IS NOT NULL) ORDER BY c.name",ct,("c",company));
    }
    public async Task<Resultado> SetConnection(string code,bool approved,string actor,CancellationToken ct){
        if(!Regex.IsMatch(code,"^[a-z0-9][a-z0-9-]{2,59}$"))return Resultado.Mal("Enter the other company's TERVOX company code.");
        await using var cn=await Open(ct);var company=await Scalar(cn,null,"SELECT current_setting('app.company_id')::bigint",ct);
        await using var owner=new NpgsqlConnection(connection);await owner.OpenAsync(ct);await using var tx=await owner.BeginTransactionAsync(ct);
        var other=await Scalar(owner,tx,"SELECT COALESCE((SELECT company_id FROM dispatch.company WHERE slug=@slug AND status='Active'),0)",ct,("slug",code));
        if(other==0||other==company)return Resultado.Mal("Select another active company using its company code.");
        if(approved)await Execute(owner,tx,"INSERT INTO dispatch.company_connection(company_id,connected_company_id,approved_by) VALUES(@c,@other,@actor) ON CONFLICT DO NOTHING",ct,("c",company),("other",other),("actor",actor));
        else await Execute(owner,tx,"DELETE FROM dispatch.company_connection WHERE company_id=@c AND connected_company_id=@other",ct,("c",company),("other",other));
        await Execute(owner,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",company.ToString()));
        await Audit(owner,tx,"connection",other,null,new(){["companyCode"]=code,["approved"]=approved},actor,null,ct);await tx.CommitAsync(ct);
        return Resultado.Bien(approved?"Approval recorded. Sharing requires approval from both companies.":"Connection approval revoked.");
    }
    public async Task<JsonArray> SharedEquipment(CancellationToken ct){
        await using var cn=await Open(ct);var company=await Scalar(cn,null,"SELECT current_setting('app.company_id')::bigint",ct);
        await using var owner=new NpgsqlConnection(connection);await owner.OpenAsync(ct);
        return await Rows(owner,null,"""
          SELECT jsonb_build_object('company',c.name,'number',e.d->>'number','group',e.d->>'group','kind',e.d->>'kind','homeBase',e.d->>'homeBase')::text
          FROM (SELECT DISTINCT ON(company_id,entity_id) company_id,entity_id,detail::jsonb->'after' d FROM dispatch.change_log WHERE entity='workspace_equipment' ORDER BY company_id,entity_id,id DESC) e
          JOIN dispatch.company c ON c.company_id=e.company_id AND c.status='Active'
          WHERE e.d->>'share'='true' AND e.d->>'status'='Active' AND EXISTS(SELECT 1 FROM dispatch.company_connection a JOIN dispatch.company_connection b ON b.company_id=a.connected_company_id AND b.connected_company_id=a.company_id WHERE a.company_id=@c AND a.connected_company_id=e.company_id)
          ORDER BY c.name,e.d->>'number'
          """,ct,("c",company));
    }
}
