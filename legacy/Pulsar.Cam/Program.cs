using System.Linq;
using Pulsar.Cam;

// Entrada do CAM legado: "pulsar-cam <pasta|arquivo.kicad_pcb> [opções]".
return CamCommand.Run(new[] { "cam" }.Concat(args).ToArray());
