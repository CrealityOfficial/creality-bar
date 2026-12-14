using System.Text.Json;
using System.Text.RegularExpressions;
namespace BambuBar.Protocol;
public static class CrealityErrors
{
 private static readonly Lazy<Dictionary<string,string>> Messages=new(()=>
 {
  using var stream=typeof(CrealityErrors).Assembly.GetManifestResourceStream("creality-errors-en.json");
  return stream is null?new():JsonSerializer.Deserialize<Dictionary<string,string>>(stream)??new();
 });
 public static string Describe(string code,string? value)
 {
  if(!Messages.Value.TryGetValue(code,out var text)) return "Creality error "+code+(string.IsNullOrWhiteSpace(value)?"":": "+value);
  string[] values=[];
  try { using var json=JsonDocument.Parse(value??"[]");if(json.RootElement.ValueKind==JsonValueKind.Array) values=json.RootElement.EnumerateArray().Select(v=>v.ToString()).ToArray(); }catch(JsonException){}
  return Regex.Replace(text,"[{]([0-9]+)[}]",m=>int.TryParse(m.Groups[1].Value,out var i)&&i<values.Length?values[i]:"?");
 }
}
