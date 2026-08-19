namespace Hera.Core.Auth;

public class Role
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public bool IsSystem { get; set; }
}
