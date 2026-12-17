using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Laplace.Endpoints.OpenAICompat.Auth;

// An administrator binds one existing principal on the host. A repository
// checkout cannot enroll a workflow or grant permissions by itself.
internal sealed record GitHubDelivery(string Environment, Guid PrincipalId, string Repository,
    string RepositoryId, string RepositoryOwnerId)
{
    internal const string Issuer = "https://token.actions.githubusercontent.com";

    internal static async Task<GitHubDelivery?> ReadAsync(string policyPath, WorkloadPolicy policy, CancellationToken ct)
    {
        var path = Path.ChangeExtension(policyPath, "github.json");
        if (policy.Environment is not ("staging" or "production") || !File.Exists(path)) return null;
        var binding = JsonSerializer.Deserialize<GitHubDelivery>(await File.ReadAllBytesAsync(path, ct), WorkloadPolicy.Json);
        if (binding is null || binding.Environment != policy.Environment || binding.PrincipalId == Guid.Empty ||
            binding.Repository?.Split('/') is not [ { Length: > 0 }, { Length: > 0 } ] ||
            !ulong.TryParse(binding.RepositoryId, out _) || !ulong.TryParse(binding.RepositoryOwnerId, out _))
            throw new InvalidDataException("Invalid GitHub deployment binding.");
        return binding;
    }

    internal WorkloadGrant? Match(JsonWebToken token, WorkloadPolicy policy)
    {
        string? Claim(string key) => token.TryGetPayloadValue<string>(key, out var value) ? value : null;
        var names = Repository.Split('/');
        var immutable = $"{names[0]}@{RepositoryOwnerId}/{names[1]}@{RepositoryId}";
        if ((token.Subject != $"repo:{Repository}:environment:{Environment}" &&
             token.Subject != $"repo:{immutable}:environment:{Environment}") ||
            Claim("repository") != Repository || Claim("repository_id") != RepositoryId ||
            Claim("repository_owner_id") != RepositoryOwnerId || Claim("environment") != Environment ||
            Claim("runner_environment") != "self-hosted" || Claim("ref") != "refs/heads/main" ||
            Claim("event_name") is not ("push" or "workflow_dispatch")) return null;
        var workflow = Claim("workflow_ref");
        if (workflow != $"{Repository}/.github/workflows/laplace.yml@refs/heads/main" &&
            workflow != $"{Repository}/.github/workflows/product-operator.yml@refs/heads/main") return null;
        return policy.Grants.SingleOrDefault(g => g.PrincipalId == PrincipalId &&
            g.Owner == "Laplace-Operations" && g.Purpose == "deployment verification" &&
            g.Workspace == "deployment-verification" && g.Scopes is ["runtime.read"]);
    }
}
