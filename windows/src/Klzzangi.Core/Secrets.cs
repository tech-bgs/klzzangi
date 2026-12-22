namespace Klzzangi.Core;

/// <summary>Where the user's own keys are kept (encrypted by Windows for this user; memory in tests).</summary>
public interface ISecrets
{
    string? Load(string name);
    void Save(string name, string value);
    void Delete(string name);
}
