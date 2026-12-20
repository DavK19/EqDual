using EqDual.Core.Settings;

namespace EqDual.Core.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void Un_json_editado_a_mano_con_nulls_duplicados_y_perfiles_incompletos_se_corrige_al_cargar()
    {
        var path = Path.Combine(Path.GetTempPath(), $"eqdual-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {
              "Headphones": [
                { "Name": "", "DevicePattern": "UGREEN", "CorrectionPreset": "TruthearGate.txt",
                  "Variants": [ { "Name": "Más graves", "File": "UGREEN - Más graves.txt" }, null ] },
                { "Name": "Sin preset", "DevicePattern": "Nova", "CorrectionPreset": null },
                null
              ],
              "ExcludePatterns": null,
              "AppRules": { "cs2.exe": "Pasos", "CS2.exe": "Música" },
              "ApoEqDualDirectory": ""
            }
            """);
        try
        {
            var s = new SettingsStore(path).Load();

            var h = Assert.Single(s.Headphones);
            Assert.Equal("UGREEN", h.Name); // sin nombre: se usa el patrón
            // La corrección activa no estaba en la lista de variantes: se agrega como «Neutra»
            Assert.Equal([new("Neutra", "TruthearGate.txt"), new("Más graves", "UGREEN - Más graves.txt")], h.AllVariants());
            Assert.Empty(s.ExcludePatterns);
            Assert.Equal("Música", Assert.Single(s.AppRules).Value); // regla repetida con otras mayúsculas: gana la última
            Assert.Equal(new AppSettings().ApoEqDualDirectory, s.ApoEqDualDirectory);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
