using FleetManager.Models;

namespace FleetManager.Services;

/// <summary>Login and user maintenance (PostgreSQL schema "seguridad").</summary>
public interface ISeguridadRepositorio
{
    Task VerificarConexionAsync(CancellationToken ct = default);

    /// <summary>Returns the user when the username exists, is active and the password matches; otherwise null.</summary>
    Task<AppUser?> AutenticarAsync(string username, string contrasena, CancellationToken ct = default);
    Task<(bool Ok,string? Error,string? Email,string? Name)> CambiarContrasenaAsync(long idUser,string actual,string nueva,string confirmacion,string? ip,CancellationToken ct=default);

    Task<List<AppUser>> ListarUsuariosAsync(CancellationToken ct = default);

    Task<Resultado> CrearUsuarioAsync(AppUserRequest req, string usuario, string? ip, CancellationToken ct = default);
    Task<Resultado> ActualizarUsuarioAsync(AppUserRequest req, string usuario, string? ip, CancellationToken ct = default);
    /// <summary>Soft delete (is_active = false). <paramref name="idActual"/> is the signed-in user, who cannot delete themselves.</summary>
    Task<Resultado> EliminarUsuarioAsync(long idUser, long idActual, string usuario, string? ip, CancellationToken ct = default);

    // Email recipients (personnel maintainer)
    Task<List<Recipient>> ListarDestinatariosAsync(CancellationToken ct = default);
    Task<Resultado> CrearDestinatarioAsync(RecipientRequest req, string usuario, string? ip, CancellationToken ct = default);
    Task<Resultado> ActualizarDestinatarioAsync(RecipientRequest req, string usuario, string? ip, CancellationToken ct = default);
    Task<Resultado> EliminarDestinatarioAsync(long idRecipient, string usuario, string? ip, CancellationToken ct = default);
    /// <summary>Returns the recipient's email, or null when not found / inactive.</summary>
    Task<string?> ObtenerDestinatarioEmailAsync(long idRecipient, CancellationToken ct = default);
}
