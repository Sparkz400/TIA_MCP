using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using TiaMcp.Model;

// hmi_classic_screen_compose station: a station (device) view from a layout spec, cloned from captured prototypes and bound to
// members of one captured structured HMI tag. Synthetic native-shaped inputs (element structure of V21 Classic exports); no TIA.
static class ClassicStationScreenTests
{
    const string Prototypes = "/hmi/screens/Prototypes", Target = "/hmi/screens/Station";

    static string Texts(string tag, params (string Culture, string Text)[] items) => "<MultilingualText ID=\"9\" CompositionName=\"" + tag + "\"><ObjectList>"
        + string.Concat(items.Select(i => "\n          <MultilingualTextItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>" + i.Culture + "</Culture><Text>\n            <body>\n              <p>" + i.Text + "</p>\n            </body>\n          </Text></AttributeList></MultilingualTextItem>"))
        + "\n        </ObjectList></MultilingualText>";
    const string Font = "<Hmi.Globalization.MultiLingualFont ID=\"9\" CompositionName=\"Font\"><ObjectList><Hmi.Globalization.FontItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>de-DE</Culture><FontFamily>Tahoma</FontFamily><FontSize>13</FontSize><FontStyle>Regular</FontStyle></AttributeList></Hmi.Globalization.FontItem></ObjectList></Hmi.Globalization.MultiLingualFont>";
    static string Box(string name, int tab) => "<Left>10</Left><Top>10</Top><Width>100</Width><Height>30</Height><ObjectName>" + name + "</ObjectName><TabIndex>" + tab + "</TabIndex>";
    static string Link(string name) => "<LinkList><Tag TargetID=\"@OpenLink\"><Name>" + name + "</Name></Tag></LinkList>";

    internal static string PrototypeScreen(string fieldMode = "Output", string labelExtra = "") =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Document>\n  <Engineering version=\"V21\" />\n  <Hmi.Screen.Screen ID=\"0\">\n    <AttributeList><Name>Prototypes</Name><Width>1024</Width><Height>768</Height></AttributeList>\n    <ObjectList>\n"
        + "      <Hmi.Screen.ScreenLayer ID=\"1\" CompositionName=\"Layers\"><AttributeList><Index>0</Index><Name /><VisibleES>true</VisibleES></AttributeList><ObjectList>\n"
        + "        <Hmi.Screen.Rectangle ID=\"2\" CompositionName=\"ScreenItems\"><AttributeList><BackColor>239, 239, 239</BackColor>" + Box("ProtoPanel", 1) + "</AttributeList><LinkList><StyleItem TargetID=\"@OpenLink\"><Name>Default</Name></StyleItem></LinkList></Hmi.Screen.Rectangle>\n"
        + "        <Hmi.Screen.Button ID=\"3\" CompositionName=\"ScreenItems\"><AttributeList>" + Box("ProtoHeader", 2) + "<Mode>Text</Mode></AttributeList><ObjectList>" + Texts("TextOff", ("de-DE", ""), ("en-GB", "")) + "</ObjectList></Hmi.Screen.Button>\n"
        + "        <Hmi.Screen.TextField ID=\"4\" CompositionName=\"ScreenItems\"><AttributeList>" + Box("ProtoHeadline", 3) + "<HorizontalAlignment>Left</HorizontalAlignment>" + labelExtra + "</AttributeList><ObjectList>" + Font + Texts("Text", ("de-DE", "Kopf"), ("en-GB", "Head")) + "</ObjectList></Hmi.Screen.TextField>\n"
        + "        <Hmi.Screen.TextField ID=\"5\" CompositionName=\"ScreenItems\"><AttributeList>" + Box("ProtoLabel", 4) + "<HorizontalAlignment>Left</HorizontalAlignment></AttributeList><ObjectList>" + Font + Texts("Text", ("de-DE", "Text"), ("en-GB", "Text")) + "</ObjectList></Hmi.Screen.TextField>\n"
        + "        <Hmi.Screen.IOField ID=\"6\" CompositionName=\"ScreenItems\"><AttributeList><FieldLength>3</FieldLength><FormatPattern>999</FormatPattern>" + Box("ProtoValue", 5) + "<HorizontalAlignment>Left</HorizontalAlignment><Mode>" + fieldMode + "</Mode><Unit /></AttributeList><ObjectList>" + Font
        + "<Hmi.Screen.Property ID=\"9\" CompositionName=\"Properties\"><AttributeList><Name>ProcessValue</Name></AttributeList><ObjectList><Hmi.Dynamic.TagConnectionDynamic ID=\"9\" CompositionName=\"Dynamic\"><AttributeList><Indirect>false</Indirect></AttributeList>" + Link("Proto.Value") + "</Hmi.Dynamic.TagConnectionDynamic></ObjectList></Hmi.Screen.Property></ObjectList></Hmi.Screen.IOField>\n"
        + "        <Hmi.Screen.Line ID=\"7\" CompositionName=\"ScreenItems\"><AttributeList><EndLeft>110</EndLeft><EndTop>50</EndTop><Height>0</Height><Left>10</Left><ObjectName>ProtoLine</ObjectName><StartLeft>10</StartLeft><StartTop>50</StartTop><TabIndex>6</TabIndex><Top>50</Top><Width>100</Width></AttributeList></Hmi.Screen.Line>\n"
        + "        <Hmi.Screen.FaceplateInstance ID=\"8\" CompositionName=\"ScreenItems\"><AttributeList><FaceplateTypeName>Lamp V 1.0.0</FaceplateTypeName><Height>30</Height><Left>10</Left><ObjectName>ProtoLed</ObjectName><TabIndex>7</TabIndex><Top>90</Top><Width>180</Width></AttributeList><ObjectList>"
        + "<Hmi.Screen.InterfacePropertyText ID=\"9\" CompositionName=\"Interface\"><AttributeList><Name>Caption</Name></AttributeList><ObjectList><MultilingualText ID=\"9\" CompositionName=\"Text\"><ObjectList><MultilingualTextItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>de-DE</Culture><Text>Lampe</Text></AttributeList></MultilingualTextItem><MultilingualTextItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>en-GB</Culture><Text>Lamp</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></Hmi.Screen.InterfacePropertyText>"
        + "<Hmi.Screen.InterfacePropertySimple ID=\"9\" CompositionName=\"Interface\"><AttributeList><Name>State</Name></AttributeList><ObjectList><Hmi.Dynamic.TagConnectionDynamic ID=\"9\" CompositionName=\"Dynamic\"><AttributeList><Indirect>false</Indirect></AttributeList>" + Link("Proto.Lamp") + "</Hmi.Dynamic.TagConnectionDynamic></ObjectList></Hmi.Screen.InterfacePropertySimple></ObjectList></Hmi.Screen.FaceplateInstance>\n"
        + "        <Hmi.Screen.TextField ID=\"9\" CompositionName=\"ScreenItems\"><AttributeList><BackColor>223, 223, 223</BackColor>" + Box("ProtoIndicator", 8) + "<ForeColor>128, 128, 128</ForeColor><HorizontalAlignment>Center</HorizontalAlignment></AttributeList><ObjectList>"
        + "<Hmi.Dynamic.RangeAppearanceAnimation ID=\"9\" CompositionName=\"Animations\"><AttributeList><Name>Appearance</Name></AttributeList><ObjectList><Hmi.Dynamic.TagElementTrigger ID=\"9\" CompositionName=\"RangeTag\">" + Link("Proto.State") + "</Hmi.Dynamic.TagElementTrigger>"
        + string.Concat(new[] { "5", "6", "7" }.Select(v => "<Hmi.Dynamic.Range ID=\"9\" CompositionName=\"RangeValues\"><AttributeList><BackColor>1, 2, 3</BackColor><FlashingType>No</FlashingType><ForeColor>4, 5, 6</ForeColor><LowerLimit>" + v + "</LowerLimit><UpperLimit>" + v + "</UpperLimit></AttributeList></Hmi.Dynamic.Range>"))
        + "</ObjectList></Hmi.Dynamic.RangeAppearanceAnimation>" + Font + Texts("Text", ("de-DE", "Anzeige"), ("en-GB", "Indicator")) + "</ObjectList></Hmi.Screen.TextField>\n"
        + "      </ObjectList></Hmi.Screen.ScreenLayer>\n    </ObjectList>\n  </Hmi.Screen.Screen>\n</Document>";

    const string Blank = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Document>\n  <Engineering version=\"V21\" />\n  <Hmi.Screen.Screen ID=\"0\">\n    <AttributeList><BackColor>204, 204, 204</BackColor><Height>768</Height><Name>Station</Name><Width>1024</Width></AttributeList>\n  </Hmi.Screen.Screen>\n</Document>";

    static string Member(string name, string children = null) => "<Hmi.Tag." + (name.StartsWith("[", StringComparison.Ordinal) ? "TagArrayMember" : "TagStructureMember") + " ID=\"9\" CompositionName=\"Members\"><AttributeList><Name>" + name + "</Name></AttributeList>"
        + (children == null ? "" : "<ObjectList>" + children + "</ObjectList>") + "</Hmi.Tag." + (name.StartsWith("[", StringComparison.Ordinal) ? "TagArrayMember" : "TagStructureMember") + ">";
    internal static string TagTable(string table = "Station_A", string root = "StationA_DB.HMI") =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V21\" /><Hmi.Tag.TagTable ID=\"0\"><AttributeList><Name>" + table + "</Name></AttributeList><ObjectList>"
        + "<Hmi.Tag.Tag ID=\"1\" CompositionName=\"Tags\"><AttributeList><Name>" + root + "</Name></AttributeList><LinkList><DataType TargetID=\"@OpenLink\"><Name>StationValues</Name></DataType></LinkList><ObjectList>"
        + Member("Values", Member("Voltage", Member("[0]") + Member("[1]") + Member("[2]")) + Member("Power") + Member("Energy"))
        + Member("Status", Member("Running") + Member("Fault"))
        + "</ObjectList></Hmi.Tag.Tag><Hmi.Tag.Tag ID=\"2\" CompositionName=\"Tags\"><AttributeList><Name>Proto</Name></AttributeList><ObjectList>" + Member("Value") + Member("Lamp") + Member("State") + "</ObjectList></Hmi.Tag.Tag>"
        + "</ObjectList></Hmi.Tag.TagTable></Document>";

    static JObject Proto(string item) => new JObject { ["sourceScreenPath"] = Prototypes, ["sourceItem"] = item };
    internal static JObject Spec(string root = "StationA_DB.HMI") => new JObject
    {
        ["tagRoot"] = root, ["culture"] = "de-DE", ["namePrefix"] = "StA",
        ["prototypes"] = new JObject { ["panel"] = Proto("ProtoPanel"), ["header"] = Proto("ProtoHeader"), ["headline"] = Proto("ProtoHeadline"), ["label"] = Proto("ProtoLabel"),
            ["field"] = Proto("ProtoValue"), ["separator"] = Proto("ProtoLine"), ["led"] = Proto("ProtoLed"), ["indicator"] = Proto("ProtoIndicator") },
        ["panels"] = new JArray(
            new JObject { ["left"] = 10, ["top"] = 10, ["width"] = 500, ["title"] = "Messwerte", ["columns"] = 3, ["rows"] = new JArray(
                new JObject { ["headers"] = new JArray("L1", "L2", "L3") },
                new JObject { ["label"] = "Spannung", ["fields"] = new JArray(new[] { "[0]", "[1]", "[2]" }.Select(i => new JObject { ["member"] = "Values.Voltage" + i, ["format"] = "999.9", ["unit"] = "V" })) },
                new JObject { ["label"] = "Leistung", ["fields"] = new JArray(new JObject { ["member"] = "Values.Power", ["format"] = "s9999.99", ["unit"] = "kW" }) },
                new JObject { ["label"] = "Energie", ["fields"] = new JArray(new JObject { ["member"] = "Values.Energy", ["format"] = "999999" }) }) },
            new JObject { ["left"] = 520, ["top"] = 10, ["width"] = 490, ["title"] = "Zustand", ["rows"] = new JArray(
                new JObject { ["cells"] = new JArray(new JObject { ["led"] = new JObject { ["text"] = "Bereit", ["member"] = "Status.Running" } },
                    new JObject { ["indicator"] = new JObject { ["text"] = "Störung", ["member"] = "Status.Fault", ["on"] = new JObject { ["backColor"] = "255, 0, 0", ["foreColor"] = "255, 255, 255" } } }) },
                new JObject { ["note"] = "Werte des Messgeräts" }) })
    };

    static Dictionary<string, XDocument> Sources(string prototypes = null) => new Dictionary<string, XDocument>(StringComparer.Ordinal)
        { [Prototypes] = HmiPreservationRules.ReadXml(prototypes ?? PrototypeScreen()), [Target] = HmiPreservationRules.ReadXml(Blank) };
    static XDocument[] Tags(params string[] tables) => (tables.Length == 0 ? new[] { TagTable() } : tables).Select(HmiPreservationRules.ReadXml).ToArray();
    static XDocument Compose(JObject spec, out JObject station, XDocument[] tags = null, string prototypes = null)
    {
        var sources = Sources(prototypes);
        return ClassicScreenComposer.Compose(sources[Target], sources, new JObject { ["station"] = spec }, tags ?? Tags(), out station);
    }
    static string Attr(XElement item, string name) => ClassicScreenPreflight.Attribute(item, name);
    static XElement[] Items(XDocument screen, string type) => ClassicScreenPreflight.Items(screen).Where(i => i.Name.LocalName == type).ToArray();

    internal static void Run(Action<string, Action> check)
    {
        void Assert(bool value, string label) { if (!value) throw new Exception(label); }
        void Refuse(Action action, string fragment, string label)
        {
            try { action(); }
            catch (ArgumentException error) { if (fragment == null || error.Message.Contains(fragment)) return; throw new Exception(label + ": unexpected message " + error.Message); }
            throw new Exception("Expected a refusal: " + label);
        }

        check("A two-panel station view composes from prototypes: one new layer, unique names, hex IDs, output fields bound to quoted member references", () => {
            var screen = Compose(Spec(), out var station);
            var layer = screen.Descendants("Hmi.Screen.ScreenLayer").Single();
            Assert(Attr(layer, "Index") == "0" && Attr(layer, "Name") == "" && Attr(layer, "VisibleES") == "true" && (string)layer.Attribute("CompositionName") == "Layers", "one layer: Index 0, empty name, VisibleES");
            var items = ClassicScreenPreflight.Items(screen).ToArray();
            Assert(items.Length == station.Value<int>("itemCount"), "item count");
            // Panel 1: rectangle, header, headline, three column headers, two separators (between the three field rows), three labels, five fields.
            // Panel 2: rectangle, header, headline, LED, indicator and the note (a cell row is not separated from the note).
            Assert(items.Length == (3 + 3 + 2 + 3 + 5) + (3 + 2 + 1), "item total: " + items.Length);
            Assert(items.Select(i => Attr(i, "ObjectName")).Distinct().Count() == items.Length && items.All(i => Attr(i, "ObjectName").StartsWith("StA_", StringComparison.Ordinal)), "unique prefixed names");
            var ids = screen.Descendants().Attributes("ID").Select(a => a.Value).ToArray();
            Assert(ids.Distinct().Count() == ids.Length && ids.Select((v, i) => v == i.ToString("X")).All(x => x), "IDs renumbered as export-local hex");
            var tabs = items.Select(i => Attr(i, "TabIndex")).Where(t => t != null).Select(int.Parse).OrderBy(v => v).ToArray();
            Assert(tabs.SequenceEqual(Enumerable.Range(1, tabs.Length)), "tab indexes 1..N");
            var fields = Items(screen, "Hmi.Screen.IOField");
            Assert(fields.Length == 5 && fields.All(f => Attr(f, "Mode") == "Output" && Attr(f, "HorizontalAlignment") == "Right" && Attr(f, "FieldLength") == Attr(f, "FormatPattern").Length.ToString()), "output fields: right aligned, FieldLength = FormatPattern length");
            var power = fields.Single(f => f.Descendants("Tag").Single().Element("Name").Value == "\"StationA_DB.HMI\".Values.Power");
            Assert(Attr(power, "FormatPattern") == "s9999.99" && Attr(power, "FieldLength") == "8" && Attr(power, "Unit") == "kW", "sign counts in FieldLength");
            Assert(fields.Count(f => Attr(f, "Unit") == "") == 1, "no unit leaves Unit empty");
            Assert(station["memberReferences"].Values<string>().SequenceEqual(new[] { "\"StationA_DB.HMI\".Values.Voltage[0]", "\"StationA_DB.HMI\".Values.Voltage[1]", "\"StationA_DB.HMI\".Values.Voltage[2]",
                "\"StationA_DB.HMI\".Values.Power", "\"StationA_DB.HMI\".Values.Energy", "\"StationA_DB.HMI\".Status.Running", "\"StationA_DB.HMI\".Status.Fault" }), "member references in layout order: " + station["memberReferences"]);
            // Three-column rows: the single-field rows sit in the rightmost column, under L3.
            var voltage2 = fields.Single(f => f.Descendants("Tag").Single().Element("Name").Value.EndsWith("Voltage[2]", StringComparison.Ordinal));
            Assert(Attr(power, "Left") == Attr(voltage2, "Left"), "single values right-aligned to the last column");
            var preflight = ClassicScreenPreflight.Check(screen, Sources()[Target], Sources().Values, ClassicScreenPreflight.NativeTags(Tags()));
            Assert(preflight.Value<int>("itemCount") == items.Length, "preflight accepts the composed screen and every reference resolves");
        });
        check("Station lines set Start/End points with the rectangle; rich text is body/p without whitespace and only the culture has text", () => {
            var screen = Compose(Spec(), out _);
            foreach (var line in Items(screen, "Hmi.Screen.Line"))
            {
                int left = int.Parse(Attr(line, "Left")), top = int.Parse(Attr(line, "Top")), width = int.Parse(Attr(line, "Width"));
                Assert(Attr(line, "Height") == "0" && Attr(line, "StartTop") == top.ToString() && Attr(line, "EndTop") == top.ToString()
                    && Attr(line, "StartLeft") == left.ToString() && Attr(line, "EndLeft") == (left + width).ToString(), "consistent line " + Attr(line, "ObjectName"));
            }
            var headline = Items(screen, "Hmi.Screen.TextField").First(t => t.Descendants("p").Any(p => p.Value == "Messwerte"));
            var texts = headline.Element("ObjectList").Elements("MultilingualText").Single().Descendants("MultilingualTextItem").ToArray();
            Assert(texts.Single(t => Attr(t, "Culture") == "de-DE").Element("AttributeList").Element("Text").ToString(SaveOptions.DisableFormatting) == "<Text><body><p>Messwerte</p></body></Text>", "de-DE rich text");
            Assert(texts.Single(t => Attr(t, "Culture") == "en-GB").Element("AttributeList").Element("Text").ToString(SaveOptions.DisableFormatting) == "<Text><body><p /></body></Text>", "other cultures empty");
            // The compose tool saves unformatted: indentation inside <Text> would become part of the native text.
            var stream = new MemoryStream(); screen.Save(stream, SaveOptions.DisableFormatting);
            string saved = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            Assert(saved.Contains("<Text><body><p>Messwerte</p></body></Text>") && saved.Contains("<Text><body><p>Spannung</p></body></Text>") && saved.Contains("<Text><body><p /></body></Text>"), "saved bytes keep station rich text unformatted");
            foreach (var text in screen.Descendants("Text").Where(t => t.Element("body") != null && t.Descendants("p").Any(p => p.Value is "Messwerte" or "Spannung" or "L1" or "Werte des Messgeräts" or "Störung")))
                Assert(text.Nodes().Count() == 1 && text.Element("body").Nodes().Count() == 1, "only element children: " + text);
        });
        check("Station LED and indicator: faceplate text plain for the culture only, indicator keeps two ranges 0 and 1 with the on colors", () => {
            var screen = Compose(Spec(), out _);
            var led = Items(screen, "Hmi.Screen.FaceplateInstance").Single();
            var ledTexts = led.Descendants("MultilingualTextItem").ToDictionary(t => Attr(t, "Culture"), t => t.Element("AttributeList").Element("Text"));
            Assert(ledTexts["de-DE"].Value == "Bereit" && !ledTexts["de-DE"].HasElements && ledTexts["en-GB"].Value == "" && !ledTexts["en-GB"].Nodes().Any(), "LED text");
            Assert(led.Descendants("Tag").Single().Element("Name").Value == "\"StationA_DB.HMI\".Status.Running" && Attr(led, "Width") == "180", "LED tag and prototype size");
            var indicator = Items(screen, "Hmi.Screen.TextField").Single(t => t.Element("ObjectList").Element("Hmi.Dynamic.RangeAppearanceAnimation") != null);
            var ranges = indicator.Descendants("Hmi.Dynamic.Range").ToArray();
            Assert(ranges.Length == 2 && Attr(ranges[0], "LowerLimit") == "0" && Attr(ranges[0], "UpperLimit") == "0" && Attr(ranges[1], "LowerLimit") == "1" && Attr(ranges[1], "UpperLimit") == "1", "two ranges 0 and 1");
            Assert(Attr(ranges[1], "BackColor") == "255, 0, 0" && Attr(ranges[1], "ForeColor") == "255, 255, 255" && Attr(ranges[0], "BackColor") == "1, 2, 3", "on colors set, off colors kept");
            Assert(indicator.Descendants("Tag").Single().Element("Name").Value == "\"StationA_DB.HMI\".Status.Fault", "indicator tag");
        });
        check("A plain root name stays unquoted; a station view on a screen with layers appends to the selected layer", () => {
            var spec = Spec("StationHmi");
            var screen = Compose(spec, out var station, Tags(TagTable(root: "StationHmi")));
            Assert(station["memberReferences"].Values<string>().All(r => r.StartsWith("StationHmi.", StringComparison.Ordinal)) && station.Value<string>("rootReference") == "StationHmi", "unquoted");
            var sources = Sources();
            var withLayer = ClassicScreenComposer.Compose(sources[Prototypes], sources, new JObject { ["station"] = Spec() }, Tags(), out var appended);
            Assert(withLayer.Descendants("Hmi.Screen.ScreenLayer").Count() == 1 && ClassicScreenPreflight.Items(withLayer).Count() == 8 + appended.Value<int>("itemCount"), "appended to the existing layer");
        });
        check("Every station member path must resolve to a leaf of the one captured root tag", () => {
            JObject With(Action<JObject> edit) { var s = Spec(); edit(s); return s; }
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][2]["fields"][0]["member"] = "Values.Missing"), out _), "does not exist below", "unknown member");
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][2]["fields"][0]["member"] = "Values.Voltage"), out _), "is a structure", "structure member");
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][2]["fields"][0]["member"] = "Values.Voltage[3]"), out _), "does not exist below", "array index outside the export");
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][2]["fields"][0]["member"] = "Values.Power\"; x"), out _), "dotted member path", "invalid member text");
            Refuse(() => Compose(Spec(), out _, Array.Empty<XDocument>()), "no tag export", "no tag evidence");
            Refuse(() => Compose(Spec("Other.HMI"), out _), "No captured HMI tag is named", "unknown root");
            Refuse(() => Compose(Spec(), out _, Tags(TagTable(), TagTable("Station_B"))), "More than one", "ambiguous root");
            Refuse(() => Compose(Spec("\"StationA_DB.HMI\""), out _), "without quotes", "quoted root");
        });
        check("Station prototypes must have the expected native type, tag links and output mode", () => {
            JObject With(Action<JObject> edit) { var s = Spec(); edit(s); return s; }
            Refuse(() => Compose(Spec(), out _, null, PrototypeScreen("InputOutput")), "Mode Output", "input field prototype");
            Refuse(() => Compose(With(s => s["prototypes"]["field"] = Proto("ProtoLabel")), out _), "output IO field", "wrong prototype type");
            Refuse(() => Compose(With(s => s["prototypes"]["label"] = Proto("ProtoIndicator")), out _), "no tag link", "label with a tag link");
            Refuse(() => Compose(With(s => ((JObject)s["prototypes"]).Remove("separator")), out _), "station.prototypes.separator", "missing prototype");
            Refuse(() => Compose(With(s => s["prototypes"]["chart"] = Proto("ProtoPanel")), out _), "accepts only", "unknown prototype role");
            Refuse(() => Compose(With(s => s["prototypes"]["panel"]["attributes"] = new JObject { ["Left"] = 5 }), out _), "layout sets Left", "layout attribute override");
            var restyled = Compose(With(s => s["prototypes"]["panel"]["attributes"] = new JObject { ["BackColor"] = "200, 200, 200" }), out _);
            Assert(Items(restyled, "Hmi.Screen.Rectangle").All(r => Attr(r, "BackColor") == "200, 200, 200"), "prototype restyle of an existing scalar");
            Refuse(() => Compose(With(s => s["culture"] = "fr-FR"), out _), "no single fr-FR entry", "culture missing in the prototype");
        });
        check("Station layout refusals: bounds, columns, formats, row shapes, names", () => {
            JObject With(Action<JObject> edit) { var s = Spec(); edit(s); return s; }
            Refuse(() => Compose(With(s => s["panels"][1]["left"] = 600), out _), "outside the 1024x768 screen", "panel outside the screen");
            Refuse(() => Compose(With(s => ((JArray)s["panels"][0]["rows"][1]["fields"]).Add(new JObject { ["member"] = "Values.Power", ["format"] = "99" })), out _), null, "four fields");
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][2]["fields"][0]["format"] = "9,9"), out _), "FormatPattern", "format");
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][0]["note"] = "x"), out _), "must be one of", "two row kinds");
            Refuse(() => Compose(With(s => s["panels"][0]["rows"][0]["label"] = "x"), out _), "must be one of", "label beside headers");
            Refuse(() => Compose(With(s => s["namePrefix"] = "St A"), out _), "namePrefix", "prefix");
            Refuse(() => Compose(With(s => s["panels"][0]["height"] = 60), out _), "height", "panel too low");
            Refuse(() => Compose(With(s => s["extra"] = 1), out _), null, "unknown station field");
            Refuse(() => Compose(With(s => s["panels"][1]["rows"][0]["cells"][1]["indicator"]["on"]["backColor"] = "255,0,0"), out _), "canonical", "color spelling");
            var sources = Sources();
            Refuse(() => ClassicScreenComposer.Compose(sources[Target], sources, new JObject { ["station"] = "x" }, Tags(), out _), "station must be an object", "station type");
            var clash = Spec(); clash["namePrefix"] = "StA";
            var once = ClassicScreenComposer.Compose(sources[Target], sources, new JObject { ["station"] = clash }, Tags(), out _);
            var again = new Dictionary<string, XDocument>(sources) { [Target] = once };
            Refuse(() => ClassicScreenComposer.Compose(once, again, new JObject { ["station"] = Spec() }, Tags(), out _), "choose another namePrefix", "name clash with the screen");
        });
        check("Station findings are advisory: overlapping panels and values that may not fit", () => {
            var spec = Spec();
            spec["panels"][1]["left"] = 300;
            spec["panels"][0]["rows"][2]["fields"][0]["format"] = "s999999999.99";
            spec["panels"][0]["rows"][2]["fields"][0]["unit"] = "kWh";
            spec["panels"][1]["width"] = 400;
            Compose(spec, out var station);
            var codes = station["findings"].Select(f => f.Value<string>("code")).ToArray();
            Assert(codes.Contains("PanelOverlap") && codes.Contains("PossibleValueOverflow"), "findings: " + string.Join(",", codes));
        });
    }
}
