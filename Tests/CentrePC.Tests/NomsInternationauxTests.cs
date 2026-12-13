using CentrePC.Core;
using Xunit;

namespace CentrePC.Tests;

// =====================================================================================
//  Noms de personnes dans les autres écritures (cyrillique, grec, chinois, japonais,
//  coréen…) et noms rares absents des listes : jamais dans les retours d'expérience
// =====================================================================================
public class NomsInternationauxTests
{
    private static void Listes()
    {
        Sandbox.Reset();
        PersonNames.UseForTests(
            Sandbox.TestFirstNames.Concat(new[] { "David", "Иван", "민준", "太郎", "伟", "Νίκος" }),
            Sandbox.TestLastNames.Concat(new[] { "Иванов", "김", "山田", "王", "Παπαδόπουλος" }));
    }

    [Theory]
    [InlineData("Иван Иванов", true)]
    [InlineData("ИВАНОВ Иван", true)]                 // nom puis prénom, majuscules
    [InlineData("Νίκος Παπαδόπουλος", true)]
    [InlineData("ΝΙΚΟΣ ΠΑΠΑΔΟΠΟΥΛΟΣ", true)]          // sigma final
    [InlineData("김민준", true)]                       // coréen écrit d'un seul tenant
    [InlineData("김민준의 게임", true)]                 // suivi d'une particule
    [InlineData("山田太郎", true)]
    [InlineData("王伟", true)]
    [InlineData("Notes de J. Zorglub", true)]          // initiale + nom rare
    [InlineData("Agenda J.-P. Zorglub", true)]
    [InlineData("Photos de Léa", true)]                // prénom en fin de nom
    [InlineData("Jeu de Kevin", true)]
    [InlineData("사진", false)]                        // applications de Windows en coréen
    [InlineData("계산기", false)]
    [InlineData("그림판 3D", false)]
    [InlineData("Microsoft Edge", false)]
    [InlineData("Age of Empires", false)]
    [InlineData("Musique pour Zorglub", false)]        // prénom inconnu : pas de certitude
    public void Nom_de_personne_reconnu_dans_toutes_les_ecritures(string text, bool expected)
    {
        Listes();
        Assert.Equal(expected, PersonNames.HasFullName(text));
    }

    [Fact]
    public void Nom_masque_dans_un_message_d_erreur()
    {
        Listes();
        Assert.Equal("Fichier de %NOM% et %NOM% introuvable", PersonNames.MaskFullNames("Fichier de 김민준 et J. Zorglub introuvable"));
        Assert.Equal("Dossier %NOM% absent", PersonNames.MaskFullNames("Dossier Иван Иванов absent"));
        Assert.Equal("%NOM%의 사진", PersonNames.MaskFullNames("김민준의 사진"));
    }

    [Theory]
    [InlineData("Greson Parichha", true)]              // nom rare, absent des listes
    [InlineData("HIMANSHU MALVIYA", true)]
    [InlineData("DavidXanatos", true)]                 // nom collé qui commence par un prénom
    [InlineData("주식회사 이스트소프트", true)]          // autre écriture, éditeur inconnu
    [InlineData("Rockstar Games", false)]
    [InlineData("Valve Corporation", false)]
    [InlineData("Waves Audio", false)]
    [InlineData("Spotify AB", false)]
    [InlineData("Mozilla", false)]
    public void Editeur_au_nom_rare_ou_dans_une_autre_ecriture(string publisher, bool person)
    {
        Listes();
        Assert.Equal(person, PersonNames.IsPersonPublisher(publisher));
        Assert.Equal(person ? "" : publisher, Feedback.SafePublisher(publisher));
    }

    [Fact]
    public void Application_au_nom_etranger_jamais_envoyee()
    {
        Listes();
        Assert.False(Feedback.IsReportableApp("김민준의 게임", "", null, true));
        Assert.False(Feedback.IsReportableApp("Иван Иванов", "", null, true));
        Assert.False(Feedback.IsReportableApp("Jeu de Kevin", "", null, true));
        Assert.True(Feedback.IsReportableApp("계산기", "Microsoft Corporation", null, true));
        Assert.False(OnlineClassifier.IsSearchable("山田太郎", null));
    }

    [Fact]
    public void Repli_identique_quelle_que_soit_la_casse()
    {
        Assert.Equal(PersonNames.FoldWord("Νίκος"), PersonNames.FoldWord("ΝΙΚΟΣ"));
        Assert.Equal("иван", PersonNames.FoldWord("Иван"));
        Assert.Equal("김", PersonNames.FoldWord("김"));      // syllabe coréenne recomposée
        Assert.Equal("eleonore", PersonNames.FoldWord("Éléonore"));
    }
}
