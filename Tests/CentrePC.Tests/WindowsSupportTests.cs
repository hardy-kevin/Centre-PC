using System;
using System.Linq;
using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

/// <summary>Carte « Windows et sécurité » : fin des mises à jour, Windows 10 et mises à jour étendues, compatibilité Windows 11.</summary>
public class WindowsSupportTests
{
    private static readonly DateTime Today = new(2026, 12, 11);

    private static WindowsSupport.OsInfo Os(int build, string edition = "Core") => new() { Build = build, Edition = edition };

    private static WindowsSupport.Win11Check Pc(string cpu = "Intel(R) Core(TM) i5-8400 CPU @ 2.80GHz", int tpm = 2, bool uefi = true, bool? secureBoot = true) => new()
    {
        Cpu = cpu, CpuSupported = WindowsSupport.CpuSupported(cpu), RamGb = 16, SystemDiskGb = 500, TpmVersion = tpm, Uefi = uefi, SecureBoot = secureBoot
    };

    [Fact]
    public void Windows11_25H2_protege()
    {
        var v = WindowsSupport.Evaluate(Os(26200), null, Today);
        Assert.Empty(v.Issues);
        Assert.Contains(v.Lines, l => l.Contains("12 octobre 2027"));
    }

    [Fact]
    public void Windows11_24H2_plus_protege_depuis_octobre_2026()
    {
        var v = WindowsSupport.Evaluate(Os(26100), null, Today);
        Assert.Equal(DeviceStatus.Problem, v.Issues.Single().Level);
        Assert.Contains("13 octobre 2026", v.Issues[0].Text);
    }

    [Fact]
    public void Windows11_Entreprise_un_an_de_plus()
    {
        // 24H2 Entreprise : protégé jusqu'en octobre 2027
        var v = WindowsSupport.Evaluate(Os(26100, "Enterprise"), null, Today);
        Assert.DoesNotContain(v.Issues, i => i.Level == DeviceStatus.Problem);
    }

    [Fact]
    public void Version_recente_ou_preversion_inconnue_consideree_protegee()
    {
        var v = WindowsSupport.Evaluate(Os(26300), null, Today);
        Assert.Empty(v.Issues);
    }

    [Fact]
    public void Windows10_22H2_mises_a_jour_etendues_jusqu_en_2027()
    {
        var v = WindowsSupport.Evaluate(Os(19045), Pc(), Today);
        var esu = v.Issues.First();
        Assert.Equal(DeviceStatus.Warning, esu.Level);
        Assert.Contains("12 octobre 2027", esu.Text);
        // PC compatible : passage à Windows 11 proposé
        Assert.Contains(v.Issues, i => i.Text.StartsWith("Bonne nouvelle"));
    }

    [Theory]
    [InlineData("FR", true)]
    [InlineData("BE", true)]
    [InlineData("CH", false)]
    [InlineData("CA", false)]
    public void Windows10_conditions_d_inscription_selon_le_pays(string region, bool eea)
    {
        var text = WindowsSupport.Evaluate(Os(19045), Pc(), Today, region: region).Issues.First().Text;
        Assert.Equal(eea, text.Contains("programme gratuit"));
        Assert.Equal(!eea, text.Contains("Sauvegarde Windows"));
    }

    [Fact]
    public void Windows10_ancien_plus_aucune_mise_a_jour()
    {
        var v = WindowsSupport.Evaluate(Os(18362), Pc(), Today);
        Assert.Equal(DeviceStatus.Problem, v.Issues.First().Level);
        Assert.Contains("22H2", v.Issues.First().Text);
    }

    [Fact]
    public void Windows10_apres_la_fin_des_mises_a_jour_etendues()
    {
        var v = WindowsSupport.Evaluate(Os(19045), Pc(), new DateTime(2027, 11, 1));
        Assert.Equal(DeviceStatus.Problem, v.Issues.First().Level);
    }

    [Fact]
    public void Ltsc_support_long()
    {
        var v = WindowsSupport.Evaluate(Os(19044, "EnterpriseS"), Pc(), Today);
        Assert.Empty(v.Issues);
    }

    [Fact]
    public void Tpm_desactive_et_secure_boot_coupe_expliques_avec_le_bios()
    {
        var v = WindowsSupport.Evaluate(Os(19045), Pc(tpm: 0, secureBoot: false), Today, "https://exemple.test/bios");
        Assert.Contains(v.Issues, i => i.Text.Contains("TPM") && i.Actions.Any(a => a.Uri == "https://exemple.test/bios"));
        Assert.Contains(v.Issues, i => i.Text.Contains("Secure Boot"));
        Assert.DoesNotContain(v.Issues, i => i.Text.StartsWith("Bonne nouvelle"));
    }

    [Fact]
    public void Processeur_trop_ancien_pas_de_passage_a_Windows11()
    {
        var v = WindowsSupport.Evaluate(Os(19045), Pc(cpu: "Intel(R) Core(TM) i7-4770 CPU @ 3.40GHz"), Today);
        Assert.Contains(v.Issues, i => i.Text.StartsWith("Ce PC ne peut pas passer à Windows 11"));
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i7-8700K CPU @ 3.70GHz", true)]
    [InlineData("Intel(R) Core(TM) i5-10400F CPU @ 2.90GHz", true)]
    [InlineData("11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz", true)]
    [InlineData("12th Gen Intel(R) Core(TM) i5-1235U", true)]
    [InlineData("Intel(R) Core(TM) i5-7200U CPU @ 2.50GHz", false)]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H", true)]
    [InlineData("AMD Ryzen 5 3600 6-Core Processor", true)]
    [InlineData("AMD Ryzen 7 1700 Eight-Core Processor", false)]
    [InlineData("AMD Ryzen 5 2600 Six-Core Processor", null)]
    [InlineData("AMD Ryzen AI 9 HX 370 w/ Radeon 890M", true)]
    [InlineData("Intel(R) Celeron(R) N4020 CPU @ 1.10GHz", null)]
    public void Processeurs_reconnus(string cpu, bool? expected) => Assert.Equal(expected, WindowsSupport.CpuSupported(cpu));
}
