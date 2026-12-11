#!/bin/bash
# Мутации слоя документа (DocumentManager.cs): каждая собирается отдельно,
# затем проверки 1-3 драйвера; исходник после каждой мутации возвращается из git.
# Запуск: run_doc_mutations.sh <корень репозитория> <MSBuild.exe> <рабочая папка>
REPO="$1"; MSB="$2"; WORK="$3"
mutate() { # id, файл (от BecquerelMonitor/), старый текст, новый текст; ONLY="id id ..." — прогнать только их
  if [ -n "$ONLY" ] && [[ " $ONLY " != *" $1 "* ]]; then return 0; fi
  F="$REPO/BecquerelMonitor/$2"
  python "$REPO/tests/lsrm_spe/sub.py" "$F" "$3" "$4" || return 1
  "$MSB" "$REPO/BecquerelMonitor/BecquerelMonitor.csproj" -restore -t:Build -p:Configuration=Release -p:Platform=AnyCPU \
    -p:SignManifests=false -p:GenerateManifests=false -p:OutputPath=bin/Release_dm_$1/ -p:IntermediateOutputPath=obj/Release_dm_$1/ \
    -v:q -nologo > "$WORK/build_$1.log" 2>&1
  git -C "$REPO" checkout -- "${F#$REPO/}"
  case "$1" in
    DM-R-*|DM-W-SWAP|DM-W-COEF|DM-W-START)  # поля кодека и времени видят проверки 1-3
      python "$REPO/tests/lsrm_spe/run_lsrm_spe.py" "$REPO/BecquerelMonitor/bin/Release_dm_$1" "$WORK/dm_$1" --only checks > "$WORK/dm_$1.log" 2>&1
      echo "== $1: $(grep '^VERDICT' "$WORK/dm_$1.log")" ;;
    *)  # остальные — сценарии (проверка 6) и модель (проверка 7)
      python "$REPO/tests/lsrm_spe/run_scen_only.py" "$REPO/BecquerelMonitor/bin/Release_dm_$1" "$WORK/dm_$1" > "$WORK/dm_$1.log" 2>&1
      echo "== $1: rc=$? красных строк: $(grep -c '| FAIL' "$WORK/dm_$1.log")" ;;
  esac
}
export PYTHONIOENCODING=utf-8
D=DocumentManager.cs; M=Utils/LsrmImportMarks.cs; W=LsrmSqrtPolyFwhmCalibration.cs
mutate DM-R-SWAP $D 'energySpectrum.LiveTime = data.LiveTime;' 'energySpectrum.LiveTime = data.RealTime;'
mutate DM-W-SWAP $D 'data.LiveTime = energySpectrum.LiveTime;' 'data.LiveTime = energySpectrum.MeasurementTime;'
mutate DM-R-COEF $D 'energyCalibration.Coefficients = (double[])coefs.Clone();' 'energyCalibration.Coefficients = (double[])coefs.Clone(); energyCalibration.Coefficients[0] = 0.0;'
mutate DM-W-COEF $D 'cal.PolynomialOrder + 1);' 'cal.PolynomialOrder);'
mutate DM-W-START $D 'DateTime startMoment = resultData.StartTime != ResultData.UnknownStartTime ? resultData.StartTime : info.Time;' 'DateTime startMoment = info.Time;'
mutate DM-W-MASS-DEFAULT $D 'bool write = rd.SampleInfo.WeightEntered ||' 'bool write = true ||'
mutate DM-W-FWHM-FIT $D 'return (double[])lsrmModel.Coefficients.Clone();' 'return LsrmFwhmFromCalibration(rd.FwhmCalibration, cal, channels);'
mutate DM-I-FWHM-APPROX $D 'LsrmSqrtPolyFwhmCalibration.Create(c, energy, channels)' 'LsrmSqrtPolyFwhmCalibration.Create(new double[] { c[0], c[1], c[2] }, energy, channels)'
mutate DM-I-STALE-MODEL $D '                // Кривая ЛСРМ прежнего импорта к новому файлу не относится.
                DropLsrmFwhm(doc.ActiveResultData);' '                // Кривая ЛСРМ прежнего импорта к новому файлу не относится.'
mutate DM-X-NO-RESET $D '                doc.ActiveResultData.LsrmMarks = null;
                DropLsrmFwhm(doc.ActiveResultData);' '                doc.ActiveResultData.LsrmMarks = null;'
mutate DM-W-NEG-WIDTH $D 'if (!(w > 0))' 'if (false)'
mutate DM-W-TOLERANCE $D 'const double LsrmFwhmTolerance = 0.05;' 'const double LsrmFwhmTolerance = 5.0;'
mutate DM-W-COMMENT $D 'data.Comment = rd.LsrmMarks.Comment ?? "";' 'data.Comment = "";'
mutate DM-W-CARD-KEYS $D 'data.Nomer = rd.LsrmMarks.Nomer;' 'data.Nomer = null;'
mutate MD-XML-UNREGISTERED ResultData.cs '        [XmlElement(typeof(LsrmSqrtPolyFwhmCalibration))]
' ''
mutate MD-DEDX $W 'return w / d;' 'return w / (d * 1.01);'
mutate MD-RESCALE-NOOP $W '            energyCoefficients = result;' '            // energyCoefficients = result;'
mutate MD-CLONE-SHALLOW $W 'energyCoefficients = (double[])energyCoefficients.Clone(),' 'energyCoefficients = energyCoefficients,'
mutate DM-X-MARKS-KEEP $D '                doc.ActiveResultData.LsrmMarks = null;
                DropLsrmFwhm(doc.ActiveResultData);' '                DropLsrmFwhm(doc.ActiveResultData);'
mutate RD-CLONE-NOMARKS ResultData.cs 'LsrmMarks = this.LsrmMarks != null ? this.LsrmMarks.Clone() : null,' 'LsrmMarks = null,'
mutate SI-FLAGS-NOT-IN-XML SampleInfoData.cs 'public bool VolumeEntered { get; set; }' '[System.Xml.Serialization.XmlIgnore] public bool VolumeEntered { get; set; }'
mutate F10-CHANNELS-STALE LsrmSqrtPolyFwhmCalibration.cs 'channels = Math.Max(1, (int)Math.Round(channels / mul));' 'channels = channels;'
mutate F10-CSV-NOCLEAR DocumentManager.cs 'ImportReplacing(doc, () => ImportCsvToDocumentCore(doc, presetTime, fileName));' 'ImportCsvToDocumentCore(doc, presetTime, fileName);'
mutate F1-CLEAR-BEFORE DocumentManager.cs '            try
            {
                core();' '            ClearLsrmMarks(doc);
            try
            {
                core();'
mutate MR-READ-GE1 Utils/LsrmSpeFile.cs 'if (v.HasValue && v.Value > 0.0) return v;' 'if (v.HasValue && v.Value >= 1.0) return v;'
mutate MR-READ-GE0 Utils/LsrmSpeFile.cs 'if (v.HasValue && v.Value > 0.0) return v;' 'if (v.HasValue && v.Value >= 0.0) return v;'
mutate MR-READ-UPPER Utils/LsrmSpeFile.cs 'if (v.HasValue && v.Value > 0.0) return v;' 'if (v.HasValue && v.Value > 0.0 && v.Value <= 100000.0) return v;'
mutate MR-ROUND-IMPORT DocumentManager.cs 'info.Weight = data.SampleMassGrams.HasValue ? data.SampleMassGrams.Value / 1000.0 : 1.0;' 'info.Weight = data.SampleMassGrams.HasValue ? Math.Round(data.SampleMassGrams.Value / 1000.0, 3) : 1.0;'
mutate MR-ROUND-EXPORT DocumentManager.cs 'return write ? (double?)(w * 1000.0) : null;' 'return write ? (double?)Math.Round(w * 1000.0) : null;'
mutate MR-SILENT-REJECT DocumentManager.cs 'note.AppendLine(string.Format(CultureInfo.InvariantCulture, Resources.LsrmSpeNoteBadMassVolume, bad.Key, bad.Value));' ''
mutate FW-TAIL-STRICT LsrmSqrtPolyFwhmCalibration.cs 'r.Hi >= MinValidTopShare * (channels - 1);' 'r.Hi >= (channels - 1);'
mutate FW-LOW-ACCEPT LsrmSqrtPolyFwhmCalibration.cs ' && r.Lo <= MaxInvalidFraction * channels' ''
mutate F2-LSRM-MASS-STALE DocumentManager.cs 'info.Weight = data.SampleMassGrams.HasValue ? data.SampleMassGrams.Value / 1000.0 : 1.0;' 'if (data.SampleMassGrams.HasValue) info.Weight = data.SampleMassGrams.Value / 1000.0;'
mutate F2-CSV-MASS-STALE DocumentManager.cs 'info.Weight = 1.0; info.Volume = 1.0; info.WeightEntered = false; info.VolumeEntered = false;
            }
            try' '}
            try'
