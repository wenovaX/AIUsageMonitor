namespace Microsoft.Maui.Storage
{
    internal sealed class SecureStorage
    {
        public static SecureStorage Default { get; } = new();
        private readonly Dictionary<string, string> _vault = new();
        public Task<string?> GetAsync(string key) => Task.FromResult(_vault.GetValueOrDefault(key));
        public Task SetAsync(string key, string value) { _vault[key] = value; return Task.CompletedTask; }
        public bool BlockRemoval { get; set; }
        public bool Remove(string key) => !BlockRemoval && _vault.Remove(key);
    }
}
