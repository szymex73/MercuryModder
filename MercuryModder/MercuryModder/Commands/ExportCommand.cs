using System.CommandLine;
using System.Globalization;
using System.Text;
using MercuryModder.Assets;
using MercuryModder.Helpers;
using Newtonsoft.Json;
using SaturnData.Notation.Core;
using SaturnData.Notation.Serialization;
using SkiaSharp;
using SonicAudioLib.Archives;
using SonicAudioLib.CriMw;
using Tomlet;
using Tomlet.Attributes;
using Tomlet.Models;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace MercuryModder.Commands;

public class ExportCommand : ICommand
{
    static string[] GENRE_DIRS = { "Anipop", "Vocaloid", "Touhou", "2_5D", "Variety", "Original", "TanoC", "Invalid7", "Invalid8" };

    public Command Build()
    {
        Command cmd = new Command("export", "Export songs.")
        {
            new Option<DirectoryInfo>("--gameDir") {
                Description = "Game dir",
                Required = true
            },
            new Option<DirectoryInfo>("--outputDir") {
                Description = "Output",
                Required = true
            },
            new Option<int>("--startId") {
                Description = "Start ID to export",
                Required = true
            },
            new Option<int>("--infDate") {
                Description = "Wacca datecode from which to include any infernos in the output",
                Required = true
            }
        };
        
        cmd.SetAction(Command);
        
        return cmd;
    }

    public static void Command(ParseResult result)
    {
        DirectoryInfo gameDir = result.GetValue<DirectoryInfo>("--gameDir");
        DirectoryInfo outputDir = result.GetValue<DirectoryInfo>("--outputDir");
        int startId = result.GetValue<int>("--startId");
        int infDate = result.GetValue<int>("--infDate");
        PrepareCommand.Command(new PrepareCommand().Build().Parse(new string[]{"--tracks", outputDir.FullName}));

        string musicTablePath = $"{gameDir}/Mercury/Content/Table/MusicParameterTable.uasset";
        if (!File.Exists(musicTablePath)) throw new Exception($"{musicTablePath} could not be accessed!");
        UAsset musicTableAsset = new UAsset(musicTablePath, true, EngineVersion.VER_UE4_19);
        DataTableExport mpt = musicTableAsset["MusicParameterTable"] as DataTableExport;

        string unlockMusicPath = $"{gameDir}/Mercury/Content/Table/UnlockMusicTable.uasset";
        if (!File.Exists(unlockMusicPath)) throw new Exception($"{unlockMusicPath} could not be accessed!");
        UAsset unlockMusicAsset = new UAsset(unlockMusicPath, true, EngineVersion.VER_UE4_19);
        DataTableExport umt = unlockMusicAsset["UnlockMusicTable"] as DataTableExport;

        string unlockInfernoPath = $"{gameDir}/Mercury/Content/Table/UnlockInfernoTable.uasset";
        if (!File.Exists(unlockInfernoPath)) throw new Exception($"{unlockInfernoPath} could not be accessed!");
        UAsset unlockInfernoAsset = new UAsset(unlockInfernoPath, true, EngineVersion.VER_UE4_19);
        DataTableExport uit = unlockInfernoAsset["UnlockInfernoTable"] as DataTableExport;

        AcbAsset cueFile = new AcbAsset($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        List<CriAfs2Archive> banks = new List<CriAfs2Archive>();
        List<Stream> bankStreams = new List<Stream>();
        foreach (CriRow row in cueFile.StreamAwbTable.Rows)
        {
            string bankName = row.GetValue<string>("Name");
            CriAfs2Archive bank = new CriAfs2Archive();
            FileStream bankStream = File.Open($"{gameDir}/Mercury/Content/Sound/Bgm/{bankName}.awb", FileMode.Open, FileAccess.Read);
            bank.Read(bankStream);
            banks.Add(bank);
            bankStreams.Add(bankStream);
        }

        Dictionary<string, int> idStore = new();

        foreach (StructPropertyData mptEntry in mpt.Table.Data) {
            uint id = (mptEntry["UniqueID"] as UInt32PropertyData).Value;
            if (id > 99000) continue; // A bit arbitrary, but IDs that high get used for test charts internally by the game

            StructPropertyData umtEntry = umt.Table.Data.First(row => row.GetValue<int>("MusicId") == id);
            StructPropertyData? uitEntry = uit.Table.Data.FirstOrDefault(row => row.GetValue<int>("MusicId") == id, null);
            float diffInferno = mptEntry.GetValue<float>("DifficultyInfernoLv");
            if (diffInferno != 0.0f && uitEntry == null) throw new Exception($"Chart {id} has no UIT entry with Inferno present"); // Sanity check

            // Only do inf-only extract on IDs below the start ID
            if (id < startId && diffInferno != 0.0f && uitEntry.GetValue<int>("ItemActivateStartTime") >= infDate)
            {
                DirectoryInfo outDir = new DirectoryInfo($"{outputDir}/Inferno/{id}");
                Directory.CreateDirectory(outDir.ToString());

                Song.SongInfo meta = new () {
                    Difficulties = new Song.ChartDifficulty[]
                    {
                        new () {
                            Name = "inferno",
                            Difficulty = mptEntry.GetValue<float>("DifficultyInfernoLv"),
                            Designer = mptEntry.GetValue<string>("NotesDesignerInferno")
                        }
                    }
                };
                File.WriteAllText($"{outDir}/meta.toml", TomletMain.TomlStringFrom(meta));

                Song.SongExtra extra = new ()
                {
                    InfReleaseDate = DateHelper.FromWaccaTime(uitEntry.GetValue<int>("ItemActivateStartTime")),
                    InfDisableDate = DateHelper.FromWaccaTime(uitEntry.GetValue<int>("ItemActivateEndTime")),
                    InfInitItem = uitEntry.GetValue<bool>("bIsInitItem"),
                    InfRequirePurchase = uitEntry.GetValue<bool>("bRequirePurchase", true), // HAHA do not ask why this had to be done
                    InfWPCost = uitEntry.GetValue<int>("RequiredInfernoOpenWaccaPoint"),
                };
                File.WriteAllText($"{outDir}/extra.toml", TomletMain.TomlStringFrom(extra));

                string assetDir = mptEntry.GetValue<string>("AssetDirectory");
                string lowerPath = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_00.mer";
                string chartPath = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_03.mer";
                File.Copy(chartPath, $"{outDir}/inferno.mer");

                Song.ChartContainer nrm = new Song.ChartContainer(lowerPath, new NotationReadArgs());
                Song.ChartContainer inf = new Song.ChartContainer(chartPath, new NotationReadArgs());

                if (nrm.Entry.AudioFile != inf.Entry.AudioFile)
                {
                    Cue cue = cueFile.GetCue(inf.Entry.AudioFile);
                    Track track = cueFile.GetTrack(cue.TrackIds[1]);
                    CriAfs2Archive bank = banks[track.StreamAwbPortNo];
                    CriAfs2Entry entry = bank.GetById(track.StreamAwbId);
                    byte[] hcaBytes = new byte[entry.Length];
                    var trackStream = entry.Open(bankStreams[track.StreamAwbPortNo]);
                    trackStream.Read(hcaBytes);
                    trackStream.Close();
                    byte[] wavBytes = AudioHelper.ConvertHCAToWAV(hcaBytes);
                    File.WriteAllBytes($"{outDir}/track.wav", wavBytes);
                }
            }

            if (id < startId) continue; // Only run full song extract on songs above target ID
            try {                
                string chartDir = mptEntry.GetValue<string>("AssetDirectory");
                int genreId = mptEntry.GetValue<int>("ScoreGenre");
                string title = mptEntry.GetValue<string>("MusicMessage");

                // Save ID to ID store
                DirectoryInfo outDir = new DirectoryInfo($"{outputDir}/{GENRE_DIRS[genreId]}/{GenerateSlug(title)}");
                Directory.CreateDirectory(outDir.ToString());
                Console.WriteLine($"{id:0000} {outDir}");
                idStore[$"{GENRE_DIRS[genreId]}/{GenerateSlug(title)}"] = (int) id;

                // Dump all song meta
                Song.SongInfo meta = new () {
                    Title = title,
                    Artist = mptEntry.GetValue<string>("ArtistMessage"),
                    Rubi = mptEntry.GetValue<string>("Rubi"),
                    Bpm = mptEntry.GetValue<string>("Bpm"),
                    PreviewStart = mptEntry.GetValue<float>("PreviewBeginTime"),
                    PreviewLength = mptEntry.GetValue<float>("PreviewSeconds"),
                    Difficulties = new Song.ChartDifficulty[]
                    {
                        new () {
                            Name = "normal",
                            Difficulty = mptEntry.GetValue<float>("DifficultyNormalLv"),
                            Designer = mptEntry.GetValue<string>("NotesDesignerNormal")
                        },
                        new () {
                            Name = "hard",
                            Difficulty = mptEntry.GetValue<float>("DifficultyHardLv"),
                            Designer = mptEntry.GetValue<string>("NotesDesignerHard")
                        },
                        new () {
                            Name = "expert",
                            Difficulty = mptEntry.GetValue<float>("DifficultyExtremeLv"),
                            Designer = mptEntry.GetValue<string>("NotesDesignerExpert")
                        }
                    }
                };
                if (diffInferno != 0.0f) meta.Difficulties.Append(new () {
                    Name = "inferno",
                    Difficulty = diffInferno,
                    Designer = mptEntry.GetValue<string>("NotesDesignerInferno")
                });
                File.WriteAllText($"{outDir}/meta.toml", TomletMain.TomlStringFrom(meta));

                List<Song.SongTag> tags = new ();
                for (int i = 0; i < 10; i++) tags.Append((Song.SongTag) mptEntry.GetValue<int>($"MusicTagForUnlock{i}"));

                Song.SongExtra extra = new ()
                {
                    ReleaseDate = DateHelper.FromWaccaTime(umtEntry.GetValue<int>("ItemActivateStartTime")),
                    DisableDate = DateHelper.FromWaccaTime(umtEntry.GetValue<int>("ItemActivateEndTime")),
                    InitItem = umtEntry.GetValue<bool>("bIsInitItem"),

                    Tags = tags.ToArray(),
                    MovieAsset = mptEntry.GetValue<string>("MovieAssetName"),
                    Original = mptEntry.GetValue<bool>("bWaccaOriginal")
                };
                if (diffInferno != 0.0f)
                {
                    extra.InfReleaseDate = DateHelper.FromWaccaTime(uitEntry.GetValue<int>("ItemActivateStartTime"));
                    extra.InfDisableDate = DateHelper.FromWaccaTime(uitEntry.GetValue<int>("ItemActivateEndTime"));
                    extra.InfInitItem = uitEntry.GetValue<bool>("bIsInitItem");
                    extra.InfRequirePurchase = uitEntry.GetValue<bool>("bRequirePurchase");
                    extra.InfWPCost = uitEntry.GetValue<int>("RequiredInfernoOpenWaccaPoint");
                }
                File.WriteAllText($"{outDir}/extra.toml", TomletMain.TomlStringFrom(extra));

                // Save jacket
                try {
                    Texture2DAsset jacketAsset = new Texture2DAsset($"{gameDir}/Mercury/Content/UI/Textures/JACKET/S{id / 1000:00}/uT_J_S{id:00_000}.uasset");
                    SKData data = jacketAsset.Bitmap.Encode(SKEncodedImageFormat.Png, 80);
                    using (FileStream stream = File.OpenWrite($"{outDir}/jacket.png"))
                    {
                        data.SaveTo(stream);
                    }
                } catch (Exception e) {
                    Console.WriteLine($"\tError while extracting jacket: {e}");
                }

                string assetDir = mptEntry.GetValue<string>("AssetDirectory");
                string[] diffNames = {"normal", "hard", "expert", "inferno"};
                Dictionary<int, string> diffCues = new ();
                // Working w/ the assumption that either n/h/e are usually the same, and if not then all diffs have a different cue
                for (int diff = 0; diff < 4; diff++)
                {
                    if (diff == 3 && diffInferno == 0.0) continue;
                    string chartPath = $"{gameDir}/Mercury/Content/MusicData/{assetDir}/S{id:00-000}_{diff:00}.mer";

                    // Copy original chart over
                    File.Copy(chartPath, $"{outDir}/{diffNames[diff]}.mer");

                    // Load chart to get cue name
                    Song.ChartContainer cc = new Song.ChartContainer(chartPath, new NotationReadArgs());
                    diffCues.Add(diff, cc.Entry.AudioFile);
                }

                // TODO: Idk pull this out into a helper func this looks kinda bad
                if (diffCues[0] == diffCues[1] && diffCues[1] == diffCues[2])
                {
                    Cue cue = cueFile.GetCue(diffCues[0]);
                    Track track = cueFile.GetTrack(cue.TrackIds[1]);
                    CriAfs2Archive bank = banks[track.StreamAwbPortNo];
                    CriAfs2Entry entry = bank.GetById(track.StreamAwbId);
                    byte[] hcaBytes = new byte[entry.Length];
                    var trackStream = entry.Open(bankStreams[track.StreamAwbPortNo]);
                    trackStream.Read(hcaBytes);
                    trackStream.Close();
                    byte[] wavBytes = AudioHelper.ConvertHCAToWAV(hcaBytes);
                    File.WriteAllBytes($"{outDir}/track.wav", wavBytes);
                } else
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Cue cue = cueFile.GetCue(diffCues[i]);
                        Track track = cueFile.GetTrack(cue.TrackIds[1]);
                        CriAfs2Archive bank = banks[track.StreamAwbPortNo];
                        CriAfs2Entry entry = bank.GetById(track.StreamAwbId);
                        byte[] hcaBytes = new byte[entry.Length];
                        var trackStream = entry.Open(bankStreams[track.StreamAwbPortNo]);
                        trackStream.Read(hcaBytes);
                        trackStream.Close();
                        byte[] wavBytes = AudioHelper.ConvertHCAToWAV(hcaBytes);
                        File.WriteAllBytes($"{outDir}/track-{diffNames[i]}.wav", wavBytes);
                    }
                }

                if (diffInferno != 0.0f && diffCues[0] != diffCues[3])
                {
                    Cue cue = cueFile.GetCue(diffCues[3]);
                    Track track = cueFile.GetTrack(cue.TrackIds[1]);
                    CriAfs2Archive bank = banks[track.StreamAwbPortNo];
                    CriAfs2Entry entry = bank.GetById(track.StreamAwbId);
                    byte[] hcaBytes = new byte[entry.Length];
                    var trackStream = entry.Open(bankStreams[track.StreamAwbPortNo]);
                    trackStream.Read(hcaBytes);
                    trackStream.Close();
                    byte[] wavBytes = AudioHelper.ConvertHCAToWAV(hcaBytes);
                    File.WriteAllBytes($"{outDir}/track-inferno.wav", wavBytes);
                }
            } catch (Exception e)
            {
                Console.WriteLine($"Error while extracting {id:0000}:");
                Console.WriteLine(e);
            }
            Console.WriteLine("------------------------------");
        }

        IDStore.SaveToFile(idStore, $"{outputDir}/song_ids.toml");
    }

    static string GenerateSlug(string name)
    {
        // Maybe strip some other characters too, idk
        if (name.Contains("|")) name = name.Split("|")[1].Trim(); // Very situational, but for my dataset this extracts latin-character written names
        char[] invalids = System.IO.Path.GetInvalidFileNameChars();
        return String.Join("_", name.Split(invalids, StringSplitOptions.RemoveEmptyEntries) ).TrimEnd('.')
            .Replace(" ", "_")
            .Replace("-", "")
            .Replace("\"", "")
            .Replace(".", "")
            .Replace(",", "")
            .Replace("/", "");
    }
}