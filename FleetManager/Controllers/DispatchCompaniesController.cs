using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace FleetManager.Controllers;
public sealed record CompanyCreate(string Name,string Slug);
public sealed record CompanySelect(long Id);
public sealed record CompanyConnect(string Code,bool Approved);
public partial class DispatchWorkspaceController
{
    [HttpGet("companies")] public Task<IActionResult> Companies(CancellationToken ct)=>User.IsInRole(IdentidadApp.RolAdmin)?Run(async()=>await repo.Companies(ct)):Task.FromResult<IActionResult>(Forbid());
    [HttpPost("companies")] public Task<IActionResult> CreateCompany(CompanyCreate req,CancellationToken ct)=>User.IsInRole(IdentidadApp.RolAdmin)?Run(async()=>await repo.CreateCompany(req.Name??"",req.Slug??"",U(),ct)):Task.FromResult<IActionResult>(Forbid());
    [HttpPost("companies/select")] public async Task<IActionResult> SelectCompany(CompanySelect req,CancellationToken ct){if(!User.IsInRole(IdentidadApp.RolAdmin))return Forbid();var companies=await repo.Companies(ct);if(!companies.Any(c=>(long?)c?["id"]==req.Id&&c?["status"]?.ToString()=="Active"))return BadRequest();Response.Cookies.Append("tervox_company",req.Id.ToString(),new CookieOptions{HttpOnly=true,Secure=Request.IsHttps,SameSite=SameSiteMode.Strict,Path="/"});return Ok(new{ok=true});}
    [HttpGet("connections")] public Task<IActionResult> Connections(CancellationToken ct)=>User.CanManageDispatch()?Run(async()=>await repo.Connections(ct)):Task.FromResult<IActionResult>(Forbid());
    [HttpPost("connections")] public Task<IActionResult> ConnectCompany(CompanyConnect req,CancellationToken ct)=>User.CanManageDispatch()?Run(async()=>await repo.SetConnection(req.Code??"",req.Approved,U(),ct)):Task.FromResult<IActionResult>(Forbid());
    [HttpGet("shared-equipment")] public Task<IActionResult> SharedEquipment(CancellationToken ct)=>Run(async()=>await repo.SharedEquipment(ct));
}
