namespace RonMods.Analysis;

/// <summary>Stock voice folder names (docs/目录复核.md, appendix). Used to recognise and suggest, never to reject.</summary>
internal static class VoiceCharacters
{
    private const string Stock =
        "SWATJudge;SWATEli;SWATKing;SWATPrescott;SWATSwan;SWATA_01;SWATA_02;SWATA_03;SWATB_01;SWATB_02;SWATB_03;" +
        "SWATH_01;SWATH_02;SWATH_03;SWATW_01;SWATW_02;SWATW_03;SWATTemplate;SWATHelicopter;SWATJudgeLegacy;TOC;" +
        "TOC_FISA;TOC_MLO;TOC_MLOV2;TOC_Static;TOC_Legacy;TOC_Legacy2;FISA;COAST;AgencyCivilian_01;AgencyCivilian_02;" +
        "AgencyGeorgeBrixley;AgencySuspect_01;AgencySuspect_02;ApartmentsDerek;ApartmentsDylon;ApartmentsGangsterM_01;" +
        "ApartmentsShanice;BankEmployeeF_01;BankEmployeeM_01;BankEnv;BankRioterM_01;BankRioterM_02;BankRioterM_03;" +
        "BankRobberM_01;BeachfrontAnh;BeachfrontDiego;BeachfrontHue;BeachfrontPeter;BeachfrontThao;BeachfrontVinh;" +
        "BoatCivilianF01;BoatCivilianM01;BoatCrewF01;BoatCrewM01;BoatHamad;BoatKelly;BoatSahid;BoatSuspect01;" +
        "BoatSuspect02;CampusAlbert;CampusApril;CampusArchie;CampusChase;CampusJacob;CampusJung;CampusStudentF_01;" +
        "CampusStudentF_02;CampusStudentM_01;CampusStudentM_02;CampusTeacherFemale;CampusTeacherMale;" +
        "ClubCivilianFemale_1;ClubCivilianMale_1;ClubCivilianSecurity_01;ClubCivilianSecurity_02;" +
        "ClubCivilianWaitress_01;ClubSuspectMale_1;ClubSuspectMale_2;ClubSuspectMale_3;CoyoteCivilianM_01;" +
        "CoyoteCivilian_02;CoyoteSuspect_01;CoyoteSuspect_02;DatacenterCivilian_01;DatacenterCivilian_02;" +
        "DatacenterSuspectMale_01;DatacenterSuspectMale_02;DealerGangsterMale;DealerGangsterMale_Young;DealerLuis;" +
        "DealerMiguel;DealerMike;DealerRoberto;DormsCivilianFemale;DormsCivilianMale;DormsConv1_A;DormsConv1_B;" +
        "DormsHumberto;DormsMichael;DormsNathalie;DormsSuspectMale;DormsVictor;FarmCivilian_01;FarmElaine;FarmEve;" +
        "FarmSuspect_01;FarmSuspect_02;FastFoodAlejandro;FastFoodCarlos;FastFoodEnrique;FastFoodHugo;FastFoodMiguel;" +
        "FastFoodRosa;GCivilianAF_01;GCivilianAM_01;GCivilianBF_01;GCivilianBM_01;GCivilianHF_01;GCivilianHM_01;" +
        "GCivilianWF_01;GCivilianWM_01;GSuspectAF_01;GSuspectAM_01;GSuspectBF_01;GSuspectBM_01;GSuspectHF_01;" +
        "GSuspectHM_01;GSuspectWF_01;GSuspectWM_01;GasCivilian_01;GasCivilian_02;GasCrystal;GasEmployee_01;" +
        "GasSuspect_01;GasSuspect_02;GenericCivilianFemale;GenericCivilianFemale_2;GenericCivilianFemale_3;" +
        "GenericCivilianFemale_Young_01;GenericCivilianMale;GenericCivilianMale_2;GenericCivilianMale_3;" +
        "GenericCivilianMale_4;GenericCivilianMale_5;GenericSuspectFemale;GenericSuspectFemale_2;GenericSuspectMale;" +
        "GenericSuspectMale_2;GenericSuspectMale_3;GenericSuspectMale_4;GreenGloves;HospitalCivilian_01;" +
        "HospitalCivilian_02;HospitalCivilian_03;HospitalSuspectF_01;HospitalSuspectM_01;HospitalSuspectM_02;" +
        "HotelAxelRamone;HotelBelleBrady;HotelBellhopMale;HotelGuestMale1;ImporterEugeneGomez;ImporterFriend;" +
        "ImporterInspector;ImporterJackAdams;ImporterMariaLopez;ImporterTheGuard;IslandBlackSentinel01;" +
        "IslandBlackSentinel02;IslandHunter;IslandNavegantes01;IslandNavegantes02;IslandSchwarz;LawmakerCivilianFemale;" +
        "LawmakerCivilianMale;LawmakerMark;LawmakerPanicRoom;LawmakerRaul;LawmakerSven;LawmakerTobias;MethBiker;" +
        "MethCivilianMale_B;MethCivilianMale_YoungW;MethCook;MethSuspectMale_B;MethSuspectMale_YoungW;" +
        "NarcosCivilianFemale;NarcosCivilianMale;NarcosConv1_A;NarcosConv1_B;NarcosConv2_A;NarcosConv2_B;NarcosEduardo;" +
        "NarcosInformant;NarcosMarcial;NarcosSuspectOne;NarcosSuspectTwo;PenthouseCivilianMale_1;PenthouseHusband;" +
        "PenthouseLaurie;PenthouseSailor;PenthouseSuspectMale_1;PenthouseWife;PierCivilianF_01;PierCivilianM_01;" +
        "PierElenaReyes;PierSuspectM_01;PierSuspectM_02;PortAlfonso;PortAndrei;PortGangsterMale;PortSuspect_01;" +
        "PortSuspect_02;PortSuspect_03;PortVitali;RidgelineAccomplice;RidgelineGerard;RigBarricade;RigCrewM01;" +
        "RigCrewM02;RigSuspectCoward;RigSuspectF;RigSuspectHeavy;RigSuspectM01;RigSuspectM02;SinsAlex;SinsBelle;" +
        "SinsIra;SinsJock;SinsLucille;SinsMichael;SinsSuspect_01;SinsSuspect_02;Station Trainer;StationAlvarez;" +
        "StationConv;StationConv2;StationConv3;StationDoc;StationMichaels;StationPA;StationReed;StationVuley;" +
        "StreamerCassandra;StreamerDemarcus;StreamerMichael;TowerEnv;TowerMLOVIP;TowerMLO_01;TowerMLO_02;" +
        "TowerReporterF_01;TowerReporterM_01;TrainingVO;ValleyAmosVoll;ValleyCivilian_01;ValleyCivilian_02;" +
        "ValleyCivilian_03;ValleyDaniela;ValleyJane;ValleySuspect_01;ValleySuspect_02";

    private static readonly Dictionary<string, string> ByName =
        Stock.Split(';').ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyCollection<string> All => ByName.Values;

    /// <summary>Returns the stock spelling when <paramref name="folder"/> is a stock character folder.</summary>
    public static bool TryGet(string folder, out string stockName) => ByName.TryGetValue(folder, out stockName!);
}
