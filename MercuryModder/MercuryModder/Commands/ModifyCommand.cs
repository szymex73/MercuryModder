using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using MercuryModder.Assets;
using MercuryModder.Helpers;
using SaturnData.Notation.Core;
using SaturnData.Notation.Serialization;
using SkiaSharp;
using SonicAudioLib.Archives;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace MercuryModder.Commands;

public class ModifyCommand : ICommand
{
    public Command Build()
    {
        var cmd = new Command("modify", "Prepare assets to be replaced in game.")
        {
            new Option<DirectoryInfo>("--tracks") { 
                Description = "Path to a directory with the custom tracks",
                Required = true,
            },
            new Option<DirectoryInfo>("--gameDir") {
                Description = "Path to the game base directory (WindowsNoEditor)",
                Required = true
            },
            new Option<DirectoryInfo>("--output") {
                Description = "Where to output modified files",
                Required = true
            },
            new Option<bool>("--insert-first") {
                Description = "Whether to add the new tracks at the start of the list",
                Required = false
            },
            new Option<bool>("--print-modified") {
                Description = "Whether to print a list of files that will be modified",
                Required = false
            },
            new Option<int>("--start-id") {
                Description = "What ID to start counting from when adding tracks",
                DefaultValueFactory = _ => 7001,
                Required = false
            },
            new Option<bool>("--recommend") {
                Description = "Whether to mark all songs as recommended (including modified infernos)",
                Required = false
            },
            new Option<uint>("--version") {
                Description = "What game version to assign the songs to (defaults to Reverse)",
                DefaultValueFactory = _ => 5,
                Required = false
            },
            new Option<bool>("--offline") {
                Description = "Whether inject target is a Offline build (3.10.00)",
                Required = false
            },
        };
        
        cmd.SetAction(Command);
        
        return cmd;
    }

    // Used both as dir names and for genre indexing
    static string[] GENRES = new string[] { "Anipop", "Vocaloid", "Touhou", "2_5D", "Variety", "Original", "TanoC" };
    static string[] GENRES_OFFLINE = new string[] { "Anipop", "Touhou", "Variety", "Original", "TanoC" };

    public static void Command(ParseResult result)
    {
        DirectoryInfo trackDir = result.GetValue<DirectoryInfo>("--tracks");
        DirectoryInfo gameDir = result.GetValue<DirectoryInfo>("--gameDir");
        DirectoryInfo outputDir = result.GetValue<DirectoryInfo>("--output");
        bool insertFirst = result.GetValue<bool>("--insert-first");
        bool printModified = result.GetValue<bool>("--print-modified");
        int startId = result.GetValue<int>("--start-id");
        bool recommendAll = result.GetValue<bool>("--recommend");
        uint gameVersion = result.GetValue<uint>("--version");
        bool offline = result.GetValue<bool>("--offline");
        
        var songs = new List<Song>();
        foreach (var genre in GENRES)
        {
            var genreDir = Path.Combine(trackDir.ToString(), genre);
            if (!Directory.Exists(genreDir))
            {
                Console.WriteLine($"Directory {genre} does not exist, skipping...");
                continue;
            }

            foreach (var songDir in Directory.GetDirectories(genreDir))
            {
                Console.WriteLine($"Loading {songDir}");
                var song = Song.Load(songDir);
                if (!CheckCommand.CheckSong(song, out var problems, out var warnings))
                {
                    // Notify user if problems were found, skip warnings
                    if (problems.Length != 0)
                    {
                        Console.WriteLine($"Skipping {songDir} because of found problems. Please run \"MercuryMapper check --tracks {trackDir.ToString()}\" for details.");
                    }
                } else
                {
                    songs.Add(song);
                }
            }
        }

        // Rearrange songs to be in ID order
        var idStore = IDStore.ReadFromFile($"{trackDir}/song_ids.toml");
        var songIdCounter = startId;
        List<Tuple<int, Song>> sortedSongs = new List<Tuple<int, Song>>();
        foreach (Song song in songs)
        {
            var songId = -1;
            var songRelPath = song.GetRelativePath();

            if (idStore.ContainsKey(songRelPath))
            {
                songId = idStore[songRelPath];
            }
            else
            {
                while (idStore.ContainsValue(songIdCounter)) songIdCounter += 1;
                songId = songIdCounter;
                idStore[songRelPath] = songId;
                songIdCounter += 1;
            }

            if (songId == -1) throw new Exception($"Somehow songId was left at -1");

            sortedSongs.Add(new Tuple<int, Song>(songId, song));
        }
        sortedSongs.Sort((a, b) => a.Item1.CompareTo(b.Item1));

        var recommendStore = RecommendStore.ReadFromFile($"{trackDir}/recommend.toml");

        var files = new List<String>();

        var musicTablePath = $"{gameDir}/Mercury/Content/Table/MusicParameterTable.uasset";
        if (!File.Exists(musicTablePath)) throw new Exception($"{musicTablePath} could not be accessed!");
        var musicTableAsset = new UAsset(musicTablePath, true, EngineVersion.VER_UE4_19);
        var musicParameterTable = musicTableAsset["MusicParameterTable"] as DataTableExport;
        files.Add("Mercury/Content/Table/MusicParameterTable.uasset");
        files.Add("Mercury/Content/Table/MusicParameterTable.uexp");

        var infernos = new List<Song>();
        var infernoDir = Path.Combine(trackDir.ToString(), "Inferno");
        if (Directory.Exists(infernoDir))
        {
            foreach (var songDir in Directory.GetDirectories(infernoDir))
            {
                var song = Song.Load(songDir);
                int infId = Convert.ToInt32(song.Directory.Name);
                if (!CheckCommand.CheckInferno(song, out var problems, out var warnings))
                {
                    // Only fail if problems were found, skip warnings
                    if (problems.Length != 0) throw new Exception($"Found problems when loading {songDir} Inferno. Please run \"MercuryMapper check\" first.");
                }
                var mpt = musicParameterTable.Table.Data.Find(mpt => mpt.Name.ToString() == $"{infId}");
                if (mpt == null) throw new Exception($"Inferno for {infId} does not have a track in the original MPT!");
                infernos.Add(song);
            }
        } else
        {
            Console.WriteLine("No Inferno directory present, skipping injecting infernos...");
        }

        var unlockTablePath = $"{gameDir}/Mercury/Content/Table/UnlockMusicTable.uasset";
        if (!File.Exists(unlockTablePath)) throw new Exception($"{unlockTablePath} could not be accessed!");
        var unlockTableAsset = new UAsset(unlockTablePath, true, EngineVersion.VER_UE4_19);
        var unlockTable = unlockTableAsset["UnlockMusicTable"] as DataTableExport;
        files.Add("Mercury/Content/Table/UnlockMusicTable.uasset");
        files.Add("Mercury/Content/Table/UnlockMusicTable.uexp");

        var infUnlockTablePath = $"{gameDir}/Mercury/Content/Table/UnlockInfernoTable.uasset";
        if (!File.Exists(infUnlockTablePath)) throw new Exception($"{infUnlockTablePath} could not be accessed!");
        var infUnlockTableAsset = new UAsset(infUnlockTablePath, true, EngineVersion.VER_UE4_19);
        var infUnlockTable = infUnlockTableAsset["UnlockInfernoTable"] as DataTableExport;
        files.Add("Mercury/Content/Table/UnlockInfernoTable.uasset");
        files.Add("Mercury/Content/Table/UnlockInfernoTable.uexp");

        var trackData = musicParameterTable.Table.Data;
        var unlockData = unlockTable.Table.Data;
        var infUnlockData = infUnlockTable.Table.Data;

        // Clear the recommended flag for all existing songs if --recommend or recommend.toml are set
        if (recommendAll || recommendStore.Count != 0) {
            foreach (var song in trackData)
            {
                (song["bRecommend"] as BoolPropertyData).Value = false;
            }
        }

        Directory.CreateDirectory($"{outputDir}/Mercury/Content/Sound/Bgm/");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        AcbAsset cueFile = new AcbAsset($"{gameDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        CriAfs2Archive awb = new CriAfs2Archive();
        uint awbCounter = 0;
        var awbId = (uint)cueFile.AddAwb("MER_BGM_V73");

        var diveOutput = new List<DiVEwallHelper.DiVEwallSongEntry>();
        foreach (var songTuple in sortedSongs)
        {
            var songId = songTuple.Item1;
            var song = songTuple.Item2;

            Console.WriteLine($"{songId:0000} | Processing {song.Info.Title} ({song.Info.Genre})");

            bool recommend = recommendAll || recommendStore.Contains(song.GetRelativePath());
            if (insertFirst) trackData.Insert(0, GetMPTEntry(musicTableAsset, song, songId, gameVersion, recommend));
            else trackData.Add(GetMPTEntry(musicTableAsset, song, songId, gameVersion, recommend));

            unlockData.Add(GetUMTEntry(unlockTableAsset, song, songId));
            if (!song.Inferno.Dummy) infUnlockData.Add(GetUITEntry(infUnlockTableAsset, song, songId));

            var jacketDir = $"{outputDir}/Mercury/Content/UI/Textures/JACKET/S{songId / 1000:00}";
            if (!Directory.Exists(jacketDir)) Directory.CreateDirectory(jacketDir);
            var jacketFilename = $"S{songId / 1000:00}/uT_J_S{songId:00_000}";
            var jacketName = $"uT_J_S{songId:00_000}";
            var jacket = new Texture2DAsset($"{gameDir}/Mercury/Content/UI/Textures/JACKET/S00/uT_J_S00_024.uasset");
            var image = SKImage.FromEncodedData($"{song.Directory}/jacket.png");
            var bitmap = SKBitmap.FromImage(image);
            jacket.SetBitmap(bitmap);
            jacket.SetName(jacketName);
            jacket.Save($"{outputDir}/Mercury/Content/UI/Textures/JACKET/{jacketFilename}.uasset");
            files.Add($"Mercury/Content/UI/Textures/JACKET/{jacketFilename}.uasset");

            // TODO: Use audio file info from saturndata?
            // Current file setup expects either track.wav, track.wav+track-inferno.wav, or track-{easy,hard,normal,?inferno?}.wav
            // check if per-diff files are present and process accordingly, otherwise do single + optional inf
            // Default to all same cue, change names in other cases
            string[] cueNames =
            {
                $"MER_BGM_S{songId:00_000}",
                $"MER_BGM_S{songId:00_000}",
                $"MER_BGM_S{songId:00_000}",
                $"MER_BGM_S{songId:00_000}"
            };

            foreach (var wavFile in song.Directory.GetFiles("track*wav"))
            {
                var cueNameIdx = wavFile.Name switch {
                    "track.wav" => 0,
                    "track-normal.wav" => 0,
                    "track-hard.wav" => 1,
                    "track-expert.wav" => 2,
                    "track-inferno.wav" => 3,
                };
                // If using a diff-specific filename, override the cue name
                if (wavFile.Name != "track.wav") 
                {
                    cueNames[cueNameIdx] = wavFile.Name switch {
                        "track-normal.wav" => $"MER_BGM_S{songId:00_000}_NRM",
                        "track-hard.wav" => $"MER_BGM_S{songId:00_000}_HRD",
                        "track-expert.wav" => $"MER_BGM_S{songId:00_000}_EXP",
                        "track-inferno.wav" => $"MER_BGM_S{songId:00_000}_INF",
                    };
                }

                byte[] hcaBytes = AudioHelper.GetHCAFromWAVFile($"{song.Directory}/{wavFile.Name}");
                var hca = new HcaTrack(hcaBytes);
                awb.Add(new CriAfs2Entry
                {
                    Id = awbCounter,
                    FilePath = new FileInfo($"{song.Directory}/{Path.ChangeExtension(wavFile.Name, "hca")}")
                });

                var spkId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 0);
                var hdpId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 1);
                cueFile.AddCue(cueNames[cueNameIdx], new int[] { spkId, hdpId }, (int)hca.Milliseconds);
                awbCounter += 1;
            }

            var chartOutDirectory = $"{outputDir}/Mercury/Content/MusicData/S{songId:00-000}";
            Directory.CreateDirectory(chartOutDirectory);
            var nwa = new NotationWriteArgs()
            {
                ChartFormatVersion = ChartFormatVersion.Mer,
                WriteMusicFilePath = WriteMusicFilePathOption.NoExtension
            };
            song.Normal.Entry.AudioFile = cueNames[0];
            NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_00.mer", song.Normal.Entry, song.Normal.Chart, nwa);
            files.Add($"/Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_00.mer");
            song.Hard.Entry.AudioFile = cueNames[1];
            NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_01.mer", song.Hard.Entry, song.Hard.Chart, nwa);
            files.Add($"/Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_01.mer");
            song.Expert.Entry.AudioFile = cueNames[2];
            NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_02.mer", song.Expert.Entry, song.Expert.Chart, nwa);
            files.Add($"/Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_02.mer");
            if (!song.Inferno.Dummy) {
                song.Inferno.Entry.AudioFile = cueNames[3];
                NotationSerializer.ToFile($"{chartOutDirectory}/S{songId:00-000}_03.mer", song.Inferno.Entry, song.Inferno.Chart, nwa);
                files.Add($"/Mercury/Content/MusicData/S{songId:00-000}/S{songId:00-000}_03.mer");
            }

            diveOutput.Add(new DiVEwallHelper.DiVEwallSongEntry()
            {
                id = songId,
                name = song.Info.Title,
                artist = song.Info.Artist,
                version = 6, // Hardcoded to be above Reverse
                bpm = song.Info.Bpm,
                // The game needs N/H/E to be above 0, but DiVEwall can handle it being empty for dummy diffs
                diffNormal = song.Normal.Dummy ? 0f : (float)song.Normal.Entry.Level,
                diffNormalDesigner = song.Normal.Dummy ? "" : song.Normal.Entry.NotesDesigner,
                diffHard = song.Hard.Dummy ? 0f : (float)song.Hard.Entry.Level,
                diffHardDesigner = song.Hard.Dummy ? "" : song.Hard.Entry.NotesDesigner,
                diffExpert = song.Expert.Dummy ? 0f : (float)song.Expert.Entry.Level,
                diffExpertDesigner = song.Expert.Dummy ? "" : song.Expert.Entry.NotesDesigner,
                diffInferno = song.Inferno.Dummy ? 0f : (float)song.Inferno.Entry.Level,
                diffInfernoDesigner = song.Inferno.Dummy ? "" : song.Inferno.Entry.NotesDesigner,
                verAdded = 40000, // Hardcoded as "4.00.00"
                verRemoved = 0,
                infAdded = song.Inferno.Dummy ? 0 : 40000, // Hardcoded to be above Reverse if Inf is provided
            });
        }

        foreach (var song in infernos)
        {
            int infId = Convert.ToInt32(song.Directory.Name);
            var songEntry = trackData.Find(mpt => mpt.Name.ToString() == $"{infId}");
            Console.WriteLine($"{infId:0000} | Processing Inferno for {songEntry["MusicMessage"]}");

            string cueName;
            if (File.Exists(Path.Combine(song.Directory.ToString(), "track.wav"))) // Separate inf cut
            {
                byte[] hcaBytes = AudioHelper.GetHCAFromWAVFile($"{song.Directory}/track.wav");

                var hca = new HcaTrack(hcaBytes);
                awb.Add(new CriAfs2Entry
                {
                    Id = awbCounter,
                    FilePath = new FileInfo($"{song.Directory}/track.hca")
                });

                var spkId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 0);
                var hdpId = cueFile.AddTrack(awbCounter, awbId, hca.NumSamples, 1);
                cueFile.AddCue($"MER_BGM_S{infId:00_000}_INF", new int[] { spkId, hdpId }, (int)hca.Milliseconds);
                awbCounter += 1;
                cueName = $"MER_BGM_S{infId:00_000}_INF";
            }
            else // Grab the cue name from the expert chart
            {
                var expert = new Song.ChartContainer($"{gameDir}/Mercury/Content/MusicData/S{infId:00-000}/S{infId:00-000}_02.mer", new NotationReadArgs());
                cueName = expert.Entry.AudioFile;
            }

            // Edit the MPT entry
            (songEntry["NotesDesignerInferno"] as StrPropertyData).Value = FString.FromString(song.Inferno.Entry.NotesDesigner);
            (songEntry["DifficultyInfernoLv"] as FloatPropertyData).Value = (float)song.Inferno.Entry.Level;
            (songEntry["ClearNormaRateInferno"] as FloatPropertyData).Value = song.Inferno.Entry.ClearThreshold;
            if (recommendAll || recommendStore.Contains(song.GetRelativePath())) (songEntry["bRecommend"] as BoolPropertyData).Value = true;
            // Add UIT entry
            infUnlockData.Add(GetUITEntry(infUnlockTableAsset, song, infId));

            // Create the chart in the output dir
            Directory.CreateDirectory($"{outputDir}/Mercury/Content/MusicData/S{infId:00-000}");

            // Write the chart
            var nwa = new NotationWriteArgs()
            {
                ChartFormatVersion = ChartFormatVersion.Mer,
                WriteMusicFilePath = WriteMusicFilePathOption.NoExtension
            };
            song.Inferno.Entry.AudioFile = cueName;
            NotationSerializer.ToFile($"{outputDir}/Mercury/Content/MusicData/S{infId:00-000}/S{infId:00-000}_03.mer", song.Inferno.Entry, song.Inferno.Chart, nwa);
            files.Add($"/Mercury/Content/MusicData/S{infId:00-000}/S{infId:00-000}_03.mer");

            diveOutput.Add(new DiVEwallHelper.DiVEwallSongEntry()
            {
                id = infId,
                name = (songEntry["MusicMessage"] as StrPropertyData).Value.ToString(),
                artist = (songEntry["ArtistMessage"] as StrPropertyData).Value.ToString(),
                version = (songEntry["VersionNo"] as UInt32PropertyData).Value,
                bpm = (songEntry["Bpm"] as StrPropertyData).Value.ToString(),
                diffNormal = (songEntry["DifficultyNormalLv"] as FloatPropertyData).Value,
                diffNormalDesigner = (songEntry["NotesDesignerNormal"] as StrPropertyData).Value.ToString(),
                diffHard = (songEntry["DifficultyHardLv"] as FloatPropertyData).Value,
                diffHardDesigner = (songEntry["NotesDesignerHard"] as StrPropertyData).Value.ToString(),
                diffExpert = (songEntry["DifficultyExtremeLv"] as FloatPropertyData).Value,
                diffExpertDesigner = (songEntry["NotesDesignerExpert"] as StrPropertyData).Value.ToString(),
                diffInferno = (songEntry["DifficultyInfernoLv"] as FloatPropertyData).Value,
                diffInfernoDesigner = (songEntry["NotesDesignerInferno"] as StrPropertyData).Value.ToString(),
                verAdded = 0, // TODO: Figure out what should be here w/ yellow
                verRemoved = 0,
                infAdded = 40000,
            });
        }

        var awbFile = File.Open($"{outputDir}/Mercury/Content/Sound/Bgm/MER_BGM_V73.awb", FileMode.OpenOrCreate);
        awb.Write(awbFile);
        awbFile.Close();
        files.Add("Mercury/Content/Sound/Bgm/MER_BGM_V73.awb");

        var awbStream = File.Open($"{outputDir}/Mercury/Content/Sound/Bgm/MER_BGM_V73.awb", FileMode.Open);
        var hash = MD5.HashData(awbStream);
        awbStream.Close();
        cueFile.SetAwbHash("MER_BGM_V73", hash);
        cueFile.SetAwbHeader((int)awbId, awb.Header);

        cueFile.Save($"{outputDir}/Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        files.Add("Mercury/Content/Sound/Bgm/MER_BGM.uasset");
        files.Add("Mercury/Content/Sound/Bgm/MER_BGM.uexp");

        Directory.CreateDirectory($"{outputDir}/Mercury/Content/Table/");
        musicTableAsset.FixNameMapLookupIfNeeded();
        musicTableAsset.Write($"{outputDir}/Mercury/Content/Table/MusicParameterTable.uasset");
        unlockTableAsset.FixNameMapLookupIfNeeded();
        unlockTableAsset.Write($"{outputDir}/Mercury/Content/Table/UnlockMusicTable.uasset");
        infUnlockTableAsset.FixNameMapLookupIfNeeded();
        infUnlockTableAsset.Write($"{outputDir}/Mercury/Content/Table/UnlockInfernoTable.uasset");

        // Patch engine config file to increase audio bind count, each .awb needs a new bind
        // Just increasing by +10 flat for now, it slightly increases memory usage but w/e
        var DefaultEngine = File.ReadAllText($"{gameDir}/Mercury/Config/DefaultEngine.ini");
        DefaultEngine = DefaultEngine.Replace("MaxBinds=31", "MaxBinds=41");
        // Make the game work if audioswap and/or voiceadd get used
        DefaultEngine = DefaultEngine.Replace("NumBinders=16", "NumBinders=19");
        DefaultEngine = DefaultEngine.Replace("NumLoaders=16", "NumLoaders=19");
        Directory.CreateDirectory($"{outputDir}/Mercury/Config/");
        File.WriteAllText($"{outputDir}/Mercury/Config/DefaultEngine.ini", DefaultEngine);
        files.Add("Mercury/Config/DefaultEngine.ini");

        if (printModified)
        {
            Console.WriteLine("--- Modified files ---");
            files.Sort();
            foreach (String fp in files)
            {
                Console.WriteLine(fp);
            }
        }
        IDStore.SaveToFile(idStore, $"{trackDir}/song_ids.toml");
        File.WriteAllBytes($"{trackDir}/songs.tsv", DiVEwallHelper.FormatTsv(diveOutput));
    }

    private static StructPropertyData GetMPTEntry(UAsset asset, Song song, int songId, uint gameVersion, bool recommended = false, bool offline = false)
    {
        return new StructPropertyData(FName.FromString(asset, $"{songId}"), FName.FromString(asset, "MusicParameterTableData"))
        {
            Value = new List<PropertyData>
            {
                new UInt32PropertyData(FName.FromString(asset, "UniqueID")) { Value = (uint) songId },
                new StrPropertyData(FName.FromString(asset, "MusicMessage")) { Value = FString.FromString(song.Info.Title) },
                new StrPropertyData(FName.FromString(asset, "ArtistMessage")) { Value = FString.FromString(song.Info.Artist) },
                new StrPropertyData(FName.FromString(asset, "CopyrightMessage")) { Value = FString.FromString("-") },
                new UInt32PropertyData(FName.FromString(asset, "VersionNo")) { Value = gameVersion },
                new StrPropertyData(FName.FromString(asset, "AssetDirectory")) { Value = FString.FromString($"S{songId:00-000}") },
                new StrPropertyData(FName.FromString(asset, "MovieAssetName")) { Value = FString.FromString(song.Extra.MovieAsset) },
                new StrPropertyData(FName.FromString(asset, "MovieAssetNameHard")) { Value = null },
                new StrPropertyData(FName.FromString(asset, "MovieAssetNameExpert")) { Value = null },
                new StrPropertyData(FName.FromString(asset, "MovieAssetNameInferno")) { Value = null },
                new StrPropertyData(FName.FromString(asset, "JacketAssetName")) { Value = FString.FromString($"S{songId / 1000:00}/uT_J_S{songId:00_000}") },
                new StrPropertyData(FName.FromString(asset, "Rubi")) { Value = FString.FromString(song.Info.Rubi) },

                new BoolPropertyData(FName.FromString(asset, "bValidCulture_ja_JP")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_en_US")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_zh_Hant_TW")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_en_HK")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_en_SG")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_ko_KR")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_h_Hans_CN_Guest")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_h_Hans_CN_GeneralMember")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_h_Hans_CN_VipMember")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_Offline")) { Value = true },
                new BoolPropertyData(FName.FromString(asset, "bValidCulture_NoneActive")) { Value = false },

                new BoolPropertyData(FName.FromString(asset, "bRecommend")) { Value = recommended },

                new IntPropertyData(FName.FromString(asset, "WaccaPointCost")) { Value = 0 },
                new BytePropertyData(FName.FromString(asset, "bCollaboration")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = 0 },
                new BytePropertyData(FName.FromString(asset, "bWaccaOriginal")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = Convert.ToByte(song.Extra.Original) },
                new BytePropertyData(FName.FromString(asset, "TrainingLevel")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = 0 },
                new BytePropertyData(FName.FromString(asset, "Reserved")) { ByteType = BytePropertyType.Byte, EnumType = FName.FromString(asset, "None"), Value = 0 },

                new StrPropertyData(FName.FromString(asset, "Bpm")) { Value = FString.FromString(song.Info.Bpm) },
                new StrPropertyData(FName.FromString(asset, "HashTag")) { Value = FString.FromString("Nim_WAC") },

                new StrPropertyData(FName.FromString(asset, "NotesDesignerNormal")) { Value = FString.FromString(song.Normal.Entry.NotesDesigner) },
                new StrPropertyData(FName.FromString(asset, "NotesDesignerHard")) { Value = FString.FromString(song.Hard.Entry.NotesDesigner) },
                new StrPropertyData(FName.FromString(asset, "NotesDesignerExpert")) { Value = FString.FromString(song.Expert.Entry.NotesDesigner) },
                new StrPropertyData(FName.FromString(asset, "NotesDesignerInferno")) { Value = song.Inferno != null ? FString.FromString(song.Inferno.Entry.NotesDesigner) : FString.FromString("-") },

                new FloatPropertyData(FName.FromString(asset, "DifficultyNormalLv")) { Value = (float) song.Normal.Entry.Level },
                new FloatPropertyData(FName.FromString(asset, "DifficultyHardLv")) { Value = (float) song.Hard.Entry.Level },
                new FloatPropertyData(FName.FromString(asset, "DifficultyExtremeLv")) { Value = (float) song.Expert.Entry.Level },
                new FloatPropertyData(FName.FromString(asset, "DifficultyInfernoLv")) { Value = song.Inferno != null ? (float) song.Inferno.Entry.Level : 0 },

                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateNormal")) { Value = Entry.GetAutoClearThreshold(Difficulty.Normal) },
                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateHard")) { Value = Entry.GetAutoClearThreshold(Difficulty.Hard) },
                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateExtreme")) { Value = Entry.GetAutoClearThreshold(Difficulty.Expert) },
                new FloatPropertyData(FName.FromString(asset, "ClearNormaRateInferno")) { Value = song.Inferno != null ? Entry.GetAutoClearThreshold(Difficulty.Inferno) : 0 },

                new FloatPropertyData(FName.FromString(asset, "PreviewBeginTime")) { Value = song.Info.PreviewStart },
                new FloatPropertyData(FName.FromString(asset, "PreviewSeconds")) { Value = song.Info.PreviewLength },
                new IntPropertyData(FName.FromString(asset, "ScoreGenre")) {Value = offline ? Array.IndexOf(GENRES, song.Info.GenreOffline) : Array.IndexOf(GENRES, song.Info.Genre)},
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock0")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(0)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock1")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(1)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock2")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(2)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock3")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(3)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock4")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(4)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock5")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(5)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock6")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(6)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock7")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(7)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock8")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(8)) },
                new IntPropertyData(FName.FromString(asset, "MusicTagForUnlock9")) { Value = ((int)song.Extra.Tags.ElementAtOrDefault<Song.SongTag>(9)) },
                new UInt64PropertyData(FName.FromString(asset, "WorkBuffer")) { Value = 0 },
                new StrPropertyData(FName.FromString(asset, "AssetFullPath")) { Value = FString.FromString($"D:/project/Mercury/Mercury/Content//MusicData/S{songId:00-000}") }
            }
        };
    }

    private static StructPropertyData GetUMTEntry(UAsset asset, Song song, int songId)
    {
        // TODO: Allow some way of specifying custom unlock data
        // TODO: The name (Data_{songId}) doesn't seem to be respected, investigate
        return new StructPropertyData(FName.FromString(asset, $"Data_{songId}"), FName.FromString(asset, "UnlockMusicTableData"))
        {
            Value = new List<PropertyData>
            {
                new IntPropertyData(FName.FromString(asset, "MusicId")) { Value = (int) songId },
                new Int64PropertyData(FName.FromString(asset, "AdaptStartTime")) { Value = 0 },
                new Int64PropertyData(FName.FromString(asset, "AdaptEndTime")) { Value = 0 },
                new BoolPropertyData(FName.FromString(asset, "bRequirePurchase")) { Value = false },
                new IntPropertyData(FName.FromString(asset, "RequiredMusicOpenWaccaPoint")) { Value = 0 },
                new BoolPropertyData(FName.FromString(asset, "bVipPreOpen")) { Value = false },
                new StrPropertyData(FName.FromString(asset, "NameTag")) { Value = FString.FromString(song.Info.Title) },
                new StrPropertyData(FName.FromString(asset, "ExplanationTextTag")) { Value = FString.FromString(null) },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateStartTime")) { Value = song.Extra.ReleaseDate.ToWaccaTime() },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateEndTime")) { Value = song.Extra.DisableDate.ToWaccaTime() },
                new BoolPropertyData(FName.FromString(asset, "bIsInitItem")) { Value = song.Extra.InitItem },
                new IntPropertyData(FName.FromString(asset, "GainWaccaPoint")) { Value = 0 },
            }
        };
    }

    private static StructPropertyData GetUITEntry(UAsset asset, Song song, int songId)
    {
        return new StructPropertyData(FName.FromString(asset, $"{songId}"), FName.FromString(asset, "UnlockInfernoTableData"))
        {
            Value = new List<PropertyData>
            {
                new IntPropertyData(FName.FromString(asset, "MusicId")) { Value = (int) songId },
                new BoolPropertyData(FName.FromString(asset, "bRequirePurchase")) { Value = song.Extra.InfRequirePurchase },
                new IntPropertyData(FName.FromString(asset, "RequiredInfernoOpenWaccaPoint")) { Value = song.Extra.InfWPCost },
                new BoolPropertyData(FName.FromString(asset, "bVipPreOpen")) { Value = false },
                new StrPropertyData(FName.FromString(asset, "NameTag")) { Value = FString.FromString(song.Info.Title) },
                new StrPropertyData(FName.FromString(asset, "ExplanationTextTag")) { Value = FString.FromString(null) },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateStartTime")) { Value = song.Extra.InfReleaseDate.ToWaccaTime() },
                new Int64PropertyData(FName.FromString(asset, "ItemActivateEndTime")) { Value = song.Extra.InfDisableDate.ToWaccaTime() },
                new BoolPropertyData(FName.FromString(asset, "bIsInitItem")) { Value = song.Extra.InfInitItem },
                new IntPropertyData(FName.FromString(asset, "GainWaccaPoint")) { Value = 0 },
            }
        };
    }
}
