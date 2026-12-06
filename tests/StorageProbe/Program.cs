using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

var work=Path.GetFullPath(args[0]);
var fixture=Path.Combine(work,"implementation-test-files","transfer-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
File.WriteAllText(Path.Combine(fixture,".fts-test-root"),"FileTransferStation isolated test v1");
Environment.SetEnvironmentVariable("FILE_TRANSFER_STATION_TEST_ROOT",fixture);
var asm=AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("FileTransferStation"));
var type=asm.GetType("StationFileOperations",true)!;
object? Call(string name,params object?[] values)=>type.GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,values);
string Import(string source,string station,CancellationToken token=default,IProgress<long>? progress=null)=>(string)Call("Import",source,station,token,progress)!;
void Assert(bool condition,string message){if(!condition)throw new Exception(message);}
string Hash(string file)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
var results=new List<object>();
var sourceDir=Path.Combine(fixture,"source");Directory.CreateDirectory(sourceDir);
var source=Path.Combine(sourceDir,"sample.txt");File.WriteAllText(source,"ORIGINAL-USER-DATA");var expected=Hash(source);
var station=Path.Combine(fixture,"station");Directory.CreateDirectory(station);
var imports=await Task.WhenAll(Enumerable.Range(0,16).Select(_=>Task.Run(()=>Import(source,station))));
Assert(imports.Distinct(StringComparer.OrdinalIgnoreCase).Count()==16&&imports.All(x=>Hash(x)==expected)&&Hash(source)==expected,"Concurrent imports damaged data");
results.Add(new{id="TRANSFER-CONCURRENT-IMPORT",status="PASS",requests=16,uniqueOutputs=16});
var large=Path.Combine(sourceDir,"cancel.dat");File.WriteAllBytes(large,new byte[8*1024*1024]);
var cancelled=false;using(var cancellation=new CancellationTokenSource()){
 var progress=new InlineProgress(bytes=>{if(bytes>0)cancellation.Cancel();});
 try{Import(large,station,cancellation.Token,progress);}catch(TargetInvocationException error)when(error.InnerException is OperationCanceledException){cancelled=true;}
}
Assert(cancelled&&File.Exists(large)&&Directory.GetDirectories(station,".fts-import-*").Length==0,"Cancelled copy was not cleaned safely");
results.Add(new{id="TRANSFER-CANCEL-MID-COPY",status="PASS",originalPreserved=true,ownedStagingLeftovers=0});
var interrupted=Path.Combine(station,".fts-import-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(interrupted);
File.WriteAllText(Path.Combine(interrupted,".fts-owned"),"FileTransferStation import v1");File.WriteAllText(Path.Combine(interrupted,"part.dat"),"PARTIAL-DO-NOT-DELETE");
using(var lease=new FileStream(Path.Combine(interrupted,".lease"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Delete)){
 Assert((int)Call("RecoverInterruptedImports",station)! == 0,"Recovery touched active import");
}
Assert((int)Call("RecoverInterruptedImports",station)! == 1,"Interrupted import was not recovered");
Assert(Directory.GetFiles(Path.Combine(station,".fts-recovery"),"part.dat",SearchOption.AllDirectories).Any(x=>File.ReadAllText(x)=="PARTIAL-DO-NOT-DELETE"),"Recovery lost partial bytes");
results.Add(new{id="TRANSFER-CRASH-RECOVERY",status="PASS",activeLeaseRespected=true,partialBytesPreserved=true});
var recovered=(string)Call("MoveToRecovery",imports[0],station)!;Assert(File.Exists(recovered)&&Hash(recovered)==expected,"Recovery damaged committed file");
results.Add(new{id="TRANSFER-REMOVE-TO-RECOVERY",status="PASS",bytesPreserved=true});
var listRoot=Path.Combine(fixture,"many");Directory.CreateDirectory(listRoot);
for(int i=0;i<3000;i++){var file=Path.Combine(listRoot,i.ToString("D5")+".txt");File.WriteAllText(file,"");File.SetCreationTimeUtc(file,new DateTime(2026,1,1).AddSeconds(i));File.SetLastWriteTimeUtc(file,new DateTime(2026,1,1).AddSeconds(3000-i));}
var list=(string[])Call("ListRecent",listRoot,80)!;Assert(list.Length==80&&Path.GetFileName(list[0])=="02999.txt"&&Path.GetFileName(list[^1])=="02920.txt","Bounded recent list ordering failed");
results.Add(new{id="TRANSFER-BOUNDED-RECENT-LIST",status="PASS",entries=3000,returned=80});
File.WriteAllText(Path.Combine(work,"transfer-reliability-results.json"),JsonSerializer.Serialize(new{fixture,results},new JsonSerializerOptions{WriteIndented=true}));
foreach(var result in results)Console.WriteLine(JsonSerializer.Serialize(result));
sealed class InlineProgress(Action<long> action):IProgress<long>{public void Report(long value)=>action(value);}
