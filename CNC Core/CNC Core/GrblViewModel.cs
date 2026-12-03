/*
 * GrblViewModel.cs - part of CNC Controls library
 *
 * v0.48 / 2026-09-23 / Io Engineering (Terje Io)
 *
 */

/*

Copyright (c) 2019-2026, Io Engineering (Terje Io)
All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

· Redistributions of source code must retain the above copyright notice, this
list of conditions and the following disclaimer.

· Redistributions in binary form must reproduce the above copyright notice, this
list of conditions and the following disclaimer in the documentation and/or
other materials provided with the distribution.

· Neither the name of the copyright holder nor the names of its contributors may
be used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

*/

using System;
using System.Linq;
using System.Windows.Media;
using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Threading;
using CNC.GCode;

namespace CNC.Core
{
    public class GrblViewModel : MeasureViewModel
    {
        private string _tool, _probe, _message, _WPos, _MPos, _wco, _wcs, _a, _fs, _ov, _pn, _sc, _sd, _fans, _d, _gc, _h, _thcv, _thcs, _spindle;
        private string _mdiCommand, _mdiText, _fileName, _fsCwd, _materialName;
        private string[] _rtState = new string[3];
        private bool has_wco = false, _hasFans = false, _multiProbe = false;
        private SDState _sdMounted = SDState.Unmounted;
        private bool _flood, _mist, _fan0, _toolChange, _reset, _isMPos, _isJobRunning, _isProbeSuccess, _pgmEnd, _isParserStateLive, _isTloRefSet;
        private bool _isCameraVisible = false, _responseLogVerbose = false, _isProbing = false, _autoReporting = false;
        private bool _feedOverrideDisabled = false, _rpmOverrideDisabled = false, _feedHoldDisabled = false;
        private bool? _mpg;
        private int _pwm, _line, _scrollpos, _blocks = 0, _startFromBlock = 0, _executingBlock = 0, _auxinValue = -2, _autoReportInterval = 0, _spindle_num = 0;
        private int _num_tools = 0, _materialId;
        private double _feedrate = 0d;
        private double _rpm = 0d, _rpmInput = 0d, _rpmDisplay = 0d, _jogStep = 0.1d;
        private double _rpmActual = double.NaN;
        private double _feedOverride = 100d;
        private double _rapidsOverride = 100d;
        private double _rpmOverride = 100d;
        private double _thcVoltage = double.NaN;
        private string _pb_avail, _rxb_avail;
        private GrblState _grblState;
        private LatheMode _latheMode = LatheMode.Disabled;
        private HomedState _homedState = HomedState.Unknown;
        private GrblEncoderMode _encoder_ovr = GrblEncoderMode.Unknown;
        private StreamingState _streamingState;
        public SpindleState _spindleStatePrev = GCode.SpindleState.Off;

        private Thread pollThread = null;

        public Action<string> OnCommandResponseReceived;
        public Action<string> OnResponseReceived;
        public Action<string> OnGrblReset;
        public Action<string> OnRealtimeStatusProcessed;
        public Action<string> OnWCOUpdated;
        public Action<Position> OnCameraProbe;

        public delegate void GrblResetHandler();
        public event EventHandler OnCycleStart;
        public event EventHandler OnStop;

        public GrblViewModel()
        {
            _a = _pn = _fs = _sc = _tool = string.Empty;

            Clear();

            Keyboard = new KeypressHandler(this);
            MDICommand = new ActionCommand<string>(ExecuteMDI);
            StartFromBlock = new ActionCommand<int>(ExecuteStartFromBlock, canExecuteStartFromBlock);

            pollThread = new Thread(new ThreadStart(Poller.Run));
            pollThread.Start();

            _grblState.LastAlarm = 0;

            AxisLetter.PropertyChanged += Axisletter_PropertyChanged;
            Signals.PropertyChanged += Signals_PropertyChanged;
            THCSignals.PropertyChanged += THCSignals_PropertyChanged;
            OptionalSignals.PropertyChanged += OptionalSignals_PropertyChanged;
            SpindleState.PropertyChanged += SpindleState_PropertyChanged;
            AxisScaled.PropertyChanged += AxisScaled_PropertyChanged;
            Position.PropertyChanged += Position_PropertyChanged;
            MachinePosition.PropertyChanged += MachinePosition_PropertyChanged;
            WorkPositionOffset.PropertyChanged += WorkPositionOffset_PropertyChanged;
            ProbePosition.PropertyChanged += ProbePosition_PropertyChanged;
            ToolOffset.PropertyChanged += ToolOffset_PropertyChanged;
            GrblSpindles.Spindles.CollectionChanged += Spindles_CollectionChanged;
            GrblWorkParameters.Tools.CollectionChanged += Tools_CollectionChanged;
        }

        private void Tools_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (_num_tools != GrblInfo.NumTools)
            {
                _num_tools = GrblInfo.NumTools;
                OnPropertyChanged(nameof(IsToolRadiusSupported));
            }
        }

        private void Spindles_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(MultiSpindle));
        }

        private void Axisletter_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(AxisLetter));
        }

        private void WorkPositionOffset_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Core.Position))
                OnPropertyChanged(nameof(WorkPositionOffset));
        }

        ~GrblViewModel()
        {
            pollThread.Abort();
        }

        private void ToolOffset_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Core.Position))
                OnPropertyChanged(nameof(ToolOffset));
        }

        private void ProbePosition_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Core.Position))
                OnPropertyChanged(nameof(ProbePosition));
        }

        private void Position_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Core.Position))
                OnPropertyChanged(nameof(Position));
        }

        private void MachinePosition_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Core.Position))
                OnPropertyChanged(nameof(MachinePosition));
        }

        private void AxisScaled_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(AxisScaled));
        }

        private void SpindleState_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            _rpmDisplay = _spindleStatePrev == GCode.SpindleState.Off ? _rpmInput : _rpm;
            if (!(SpindleState.Value.HasFlag(GCode.SpindleState.Off | GCode.SpindleState.CW) || SpindleState.Value.HasFlag(GCode.SpindleState.Off | GCode.SpindleState.CCW)))
            {
                OnPropertyChanged(nameof(SpindleState));
                OnPropertyChanged(nameof(RPM));
                _spindleStatePrev = SpindleState.Value;
            }
        }

        private void Signals_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(Signals));
        }

        private void THCSignals_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(THCSignals));
        }

        private void OptionalSignals_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(nameof(OptionalSignals));
        }

        public void Clear()
        {
            _fileName = _mdiCommand = _mdiText = string.Empty;
            _streamingState = StreamingState.NoFile;
            _isMPos = _reset = _isJobRunning = _isProbeSuccess = _pgmEnd = _isTloRefSet = false;
            _feedOverrideDisabled = _rpmOverrideDisabled = _feedHoldDisabled = false;
            _pb_avail = _rxb_avail = _rtState[0] = _rtState[1] = _rtState[2] = _spindle = _probe = _materialName = string.Empty;
            _mpg = null;
            _line = _pwm = _scrollpos = _spindle_num = 0;
            _materialId = -1;
            _auxinValue = -2; // No value read (use a nullable type?)

            _grblState.Error = 0;
            _grblState.State = GrblStates.Unknown;
            _grblState.Substate = 0;
            _grblState.MPG = false;
            GrblState = _grblState;
            IsMPGActive = null; //??

            ClearPosition();

            Set("Pn", string.Empty);
            Set("A", string.Empty);
            Set("FS", string.Empty);
            Set("Sc", string.Empty);
            Set("T", "0");
            Set("P", "0");
            Set("Ov", string.Empty);
            Set("Ex", string.Empty);
            FsCwd = "/";
            SDCardStatus = string.Empty;
            HomedState = HomedState.Unknown;
            if (_latheMode != LatheMode.Disabled)
                LatheMode = LatheMode.Radius;

            _thcv = _thcs = string.Empty;

            IgnoreNextCycleStart = true;
        }

        public void ClearPosition()
        {
            has_wco = false;
            _MPos = _WPos = _wco = _h = string.Empty;
            MachinePosition.Zero(); // clearing this stops updates of machine position flyout when > 3 axes, seemingly due to internal timing/sequencing issue.
            WorkPosition.Clear();
            WorkPositionOffset.Clear();
            Position.Clear();
            ProgramLimits.Clear();
        }

        public void ClearSignals()
        {
            Set("Pn", string.Empty);
            IgnoreNextCycleStart = true;
        }

        public PollGrbl Poller { get; } = new PollGrbl();

        public ICommand MDICommand { get; private set; }
        public ICommand StartFromBlock { get; private set; }

        public void CameraProbed(Position position)
        {
            OnCameraProbe?.Invoke(position);
        }

        private bool ApplyCommand(string command)
        {
            bool ok;
            string ucmd = command.ToUpper();

            if ((ok = !(GrblState.State == GrblStates.Tool && !(ucmd.StartsWith("$J=") || ucmd == "$TPW" || ucmd.Contains("G10L20")))))
                MDI = command;
            else
                Message = LibStrings.FindResource("JoggingOnly");

            return ok;
        }

        private void ExecuteMDI(string command)
        {
            if (!string.IsNullOrEmpty(command) && ApplyCommand(command))
            {
                if (command.Length > 1)
                {
                    CommandLog.Add(command);
                    ResponseLog.Add(command);
                }
            }
        }

        public void ExecuteCommand(string command)
        {
            if (command != null)
            {
                if (command == string.Empty)
                {
                    MDI = command;
                    SetGrblError(0);
                }
                else if (ApplyCommand(command))
                {
                    if (ResponseLogVerbose && !string.IsNullOrEmpty(command) && (command.Length > 1 || (!char.IsControl(command[0]) && command[0] < 0x7F)))
                        ResponseLog.Add(command);
                }
            }
        }

        public void ExecuteMacro(string[] commands)
        {
            if (commands.Length > 0)
            {
                if (!(commands.Length == 1 && Grbl.SendRealtimeCommand(commands[0])))
                {
                    bool ok = true;
                    var parser = new GCodeParser();

                    for (int i = 0; i < commands.Length; i++)
                    {
                        try
                        {
                            commands[i] = commands[i].Replace("\r", "");
                            parser.ParseBlock(ref commands[i], false);
                        }
                        catch (Exception e)
                        {
                            if (!(ok = System.Windows.MessageBox.Show(string.Format(LibStrings.FindResource("LoadError").Replace("\\n", "\r"), e.Message, i + 1, commands[i]), "ioSender", System.Windows.MessageBoxButton.YesNo) == System.Windows.MessageBoxResult.Yes))
                                break;
                        }
                    }

                    if (ok) foreach (var command in commands)
                        {
                            if (ApplyCommand(command))
                            {
                                if (ResponseLogVerbose && !string.IsNullOrEmpty(command))
                                    ResponseLog.Add(command);
                            }
                        }
                }
            }
        }

        public void ExecuteMacro(string macro)
        {
            if (macro != null && macro != string.Empty)
                ExecuteMacro(macro.Split('\n'));
        }

        private bool canExecuteStartFromBlock(int block)
        {
            return IsFileLoaded && StreamingState == StreamingState.Idle;
        }
        private void ExecuteStartFromBlock(int block)
        {
            if (canExecuteStartFromBlock(block))
                StartFromBlockNum = block;
        }

        public KeypressHandler Keyboard { get; private set; }

        public bool ResponseLogVerbose { get { return _responseLogVerbose; } set { _responseLogVerbose = value; OnPropertyChanged(); } }
        public bool ResponseLogFilterRT { get; set; } = false;
        public bool ResponseLogFilterOk { get; set; } = false;
        public bool ResponseLogShowRTAll { get; set; } = false;

        public bool IsReady { get; set; } = false;
        public bool IsGrblHAL { get { return GrblInfo.IsGrblHAL; } }
        public string Firmware { get; set; } = string.Empty;
        public bool SuspendProcessing { get; set; } = false;
        public bool IgnoreNextCycleStart { get; set; } = false;

        public bool LimitTriggered {
            get {
                return Signals.Value.HasFlag(Core.Signals.LimitX) ||
                        Signals.Value.HasFlag(Core.Signals.LimitY) ||
                         Signals.Value.HasFlag(Core.Signals.LimitZ) ||
                          Signals.Value.HasFlag(Core.Signals.LimitA) ||
                           Signals.Value.HasFlag(Core.Signals.LimitB) ||
                            Signals.Value.HasFlag(Core.Signals.LimitC);
            }
        }

        #region Dependencyproperties

        public ObservableCollection<string> ResponseLog { get; private set; } = new ObservableCollection<string>();
        public ObservableCollection<string> CommandLog { get; private set; } = new ObservableCollection<string>();

        public ProgramLimits ProgramLimits { get; private set; } = new ProgramLimits();
        public string MDI { get { return _mdiCommand; } private set { _mdiCommand = value; OnPropertyChanged(); _mdiCommand = string.Empty; } }
        public string MDIText { get { return _mdiText; } set { _mdiText = value; OnPropertyChanged(); } }
        public ObservableCollection<CoordinateSystem> CoordinateSystems { get { return GrblWorkParameters.CoordinateSystems; } }
        public ObservableCollection<Tool> Tools { get { return GrblWorkParameters.Tools; } }
        public ObservableCollection<Axis> Axes { get { return GrblInfo.Axes; } }
        public ObservableCollection<Probe> Probes { get { return GrblInfo.Probes; } }
        public bool MultiProbe { get { return _multiProbe; } set { _multiProbe = value; OnPropertyChanged(); } }
        public ObservableCollection<string> SystemInfo { get { return GrblInfo.SystemInfo; } }
        public string Tool { get { return _tool; } set { _tool = GrblParserState.Tool = value; OnPropertyChanged(); } }
        public int Probe { get { return int.Parse(_probe); } set { _probe = (GrblParserState.Probe = value).ToString(); OnPropertyChanged(); } }
        public double TloReference {
            get { return GrblWorkParameters.ToolLengthOffsetReference; }
            private set {
                var setChanged = double.IsNaN(value) != double.IsNaN(GrblWorkParameters.ToolLengthOffsetReference);
                GrblWorkParameters.ToolLengthOffsetReference = value;
                if(setChanged)
                    IsTloReferenceSet = !double.IsNaN(value);
                OnPropertyChanged();
            }
        }
        public bool IsTloReferenceSet {
            get { return _isTloRefSet && !double.IsNaN(GrblWorkParameters.ToolLengthOffsetReference); }
            private set
            {
                if (_isTloRefSet != value)
                {
                    if (!(_isTloRefSet = value))
                    {
                        GrblWorkParameters.Toolsetter.Clear();
                        GrblWorkParameters.ToolLengthOffsetReference = double.NaN;
                    }
                }
                OnPropertyChanged();
            }
        }
        public bool IsToolRadiusSupported { get { return GrblInfo.NumTools > 0 && (GrblInfo.LatheModeEnabled || GrblInfo.HasCutterComp); } }

        public bool IsCameraVisible { get { return _isCameraVisible; } set { if (_isCameraVisible != value) { _isCameraVisible = value; OnPropertyChanged(); } } }

        //        public bool CanReset { get { return _canReset; } private set { if(value != _canReset) { _canReset = value; OnPropertyChanged(); } } }
        public bool GrblReset { get { return _reset; } set { if ((_reset = value)) { _grblState.Error = 0; OnPropertyChanged(); Message = ""; } } }
        public GrblState GrblState { get { return _grblState; } set { _grblState = value; OnPropertyChanged(); } }
        public bool AutoReportingEnabled { get { return _autoReporting; } set { { _autoReporting = value; OnPropertyChanged(); } } }
        public int AutoReportInterval { get { return _autoReportInterval; } private set { { _autoReportInterval = value; OnPropertyChanged(); } } }
        public bool IsGCLock { get { return _grblState.State == GrblStates.Hold || _grblState.State == GrblStates.Alarm; } }
        public bool GcodeCommandsAllowed { get { return !(IsGCLock || IsJobRunning); } }
        public bool SystemCommandsAllowed { get { return !(_grblState.State == GrblStates.Hold || (_grblState.State == GrblStates.Alarm && !IsGrblHAL)); } }
        public bool IsCheckMode { get { return _grblState.State == GrblStates.Check; } }
        public bool IsSleepMode { get { return _grblState.State == GrblStates.Sleep; } }
        public bool IsG92Active { get { return GrblParserState.IsActive("G92") != null; } }
        public bool IsToolOffsetActive { get { return IsGrblHAL ? GrblParserState.IsActive("G49") == null : !(double.IsNaN(ToolOffset.Z) || ToolOffset.Z == 0d); } }
        public bool IsJobRunning {
            get { return _isJobRunning; }
            set {
                if (_isJobRunning != value) {
                    _isJobRunning = value;
                    if (!_isJobRunning && GrblState.State != GrblStates.Tool)
                        JobTimer.Stop();
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(GcodeCommandsAllowed));
                }
            }
        }
        public bool IsProbing { get { return _isProbing; } set { _isProbing = value; OnPropertyChanged(); } }
        public bool ProgramEnd { get { return _pgmEnd; } set { _pgmEnd = value; if (_pgmEnd) OnPropertyChanged(); } }
        public int GrblError { get { return _grblState.Error; } set { _grblState.Error = value; OnPropertyChanged(); } }
        public StreamingState StreamingState { get { return _streamingState; } set { if (_streamingState != value) { _streamingState = value; OnPropertyChanged(); } } }
        public string WorkCoordinateSystem { get { return _wcs; } private set { _wcs = value; OnPropertyChanged(); } }
        public Position MachinePosition { get; private set; } = new Position();
        public Position WorkPosition { get; private set; } = new Position();
        public Position Position { get; private set; } = new Position();
        public bool IsMachinePosition { get { return _isMPos; } private set { _isMPos = value; OnPropertyChanged(); } }
        public bool IsMachinePositionKnown { get { return MachinePosition.IsSet(GrblInfo.AxisFlags); } }
        public bool SuspendPositionNotifications
        {
            get { return Position.SuspendNotifications; }
            set { Position.SuspendNotifications = MachinePosition.SuspendNotifications = value; }
        }

        public AxisLetter AxisLetter { get; private set; } = new AxisLetter();
        public EnumFlags<AxisFlags> AxisHomed { get; private set; } = new EnumFlags<AxisFlags>(AxisFlags.None);
        public Position HomePosition { get; private set; } = new Position();

        public Position WorkPositionOffset { get; private set; } = new Position();
        public Position ToolOffset { get; private set; } = new Position();
        public Position ProbePosition { get; private set; } = new Position();
        public bool IsProbeSuccess { get { return _isProbeSuccess; } private set { _isProbeSuccess = value; OnPropertyChanged(); } }
        public EnumFlags<Signals> Signals { get; private set; } = new EnumFlags<Signals>(Core.Signals.Off);
        public EnumFlags<Signals> OptionalSignals { get; set; } = new EnumFlags<Signals>(Core.Signals.Off);
        public EnumFlags<AxisFlags> AxisScaled { get; private set; } = new EnumFlags<AxisFlags>(AxisFlags.None);
        public string FileName { get { return _fileName; } set { _fileName = value; SDRewind = false; OnPropertyChanged(); OnPropertyChanged(nameof(IsFileLoaded)); OnPropertyChanged(nameof(IsPhysicalFileLoaded)); } }
        public bool IsSDCardJob { get { return FileName.StartsWith("SDCard:"); } }
        public bool SDRewind { get; set; }
        public bool IsFileLoaded { get { return _fileName != string.Empty; } }
        public int Blocks
        {
            get { return _blocks; }
            set
            {
                _blocks = value;
                if (value == 0)
                    BlockExecuting = 0;
                OnPropertyChanged();
            }
        }
        public int StartFromBlockNum { get { return _startFromBlock; } private set { _startFromBlock = value; OnPropertyChanged(); _startFromBlock = 0; } }
        public int BlockExecuting { get { return _executingBlock; } set { _executingBlock = value; OnPropertyChanged(); } }
        public string FsCwd { get { return _fsCwd; } private set { _fsCwd = value; OnPropertyChanged(); } }
        public bool IsPhysicalFileLoaded { get { return _fileName != string.Empty && (_fileName.StartsWith(@"\\") || _fileName[1] == ':'); } }
        public bool? IsMPGActive { get { return _mpg; } private set { if (_mpg != value) { _mpg = value; OnPropertyChanged(); } } }
        public string Scaling { get { return _sc; } private set { _sc = value; OnPropertyChanged(); } }
        public string SDCardStatus { get { return _sd; } private set { _sd = value; OnPropertyChanged(); } }
        public SDState SDCardMountStatus { get { return _sdMounted; } set { _sdMounted = value; OnPropertyChanged(); } }
        public bool IsHomingEnabled { get { return GrblInfo.HomingEnabled; } }
        public HomedState HomedState { get { return _homedState; } private set { _homedState = value; OnPropertyChanged(); } }
        public LatheMode LatheMode
        {
            get { return _latheMode; }
            private set
            {
                if (_latheMode != value)
                {
                    _latheMode = value;
                    if (_latheMode != LatheMode.Disabled && NumAxes == 2)
                    {
                        Position.Y = MachinePosition.Y = WorkPosition.Y = WorkPositionOffset.Y = 0d;
                    }
                    OnPropertyChanged();
                }
            }
        }
        public bool LatheModeEnabled {
            get { return GrblInfo.LatheModeEnabled; }
            set {
                OnPropertyChanged();
                Keyboard.Configure(GrblInfo.NumAxes, GrblInfo.AxisLetters, GrblInfo.LatheModeEnabled);
            }
        }
        public int NumAxes { get { return GrblInfo.NumAxes; } set { OnPropertyChanged(); } }
        public AxisFlags AxisEnabledFlags {
            get { return GrblInfo.AxisFlags; }
            set {
                OnPropertyChanged();
                if (_isMPos)
                {
                    if (has_wco)
                        Position.Set(MachinePosition - WorkPositionOffset);
                    else
                        Position.Set(MachinePosition);
                }
                else
                {
                    if (has_wco)
                        MachinePosition.Set(WorkPosition + WorkPositionOffset);
                    else if (WorkPosition.IsSet(GrblInfo.AxisFlags))
                        Position.Set(WorkPosition);
                }
            }
        }
        public int ScrollPosition { get { return _scrollpos; } set { _scrollpos = value; OnPropertyChanged(); } }
        public double JogStep { get { return _jogStep; } set { _jogStep = value; OnPropertyChanged(); } }
        public GrblEncoderMode OverrideEncoderMode { get { return _encoder_ovr; } set { _encoder_ovr = value; OnPropertyChanged(); } }

        public string RunTime { get { return JobTimer.RunTime; } set { OnPropertyChanged(); } } // Cannot be set...
                                                                                                // CO2 Laser
        public bool HasFans { get { return _hasFans; } set { _hasFans = value; OnPropertyChanged(); } }
        public bool Fan0 { get { return _fan0; } set { _fan0 = value; OnPropertyChanged(); } }
        public int LineNumber { get { return _line; } private set { _line = value; OnPropertyChanged(); } }

        public double THCVoltage { get { return _thcVoltage; } private set { _thcVoltage = value; OnPropertyChanged(); } }
        public EnumFlags<THCSignals> THCSignals { get; private set; } = new EnumFlags<THCSignals>(Core.THCSignals.Off);

        #region Spindle

        public bool MultiSpindle { get { return GrblSpindles.Spindles.Count > 1; } }
        public ObservableCollection<Spindle> Spindles { get { return GrblSpindles.Spindles; } }
        public int SpindleNum {
            get { return _spindle_num; }
            set {
                if (value < Spindles.Count)
                {
                    _spindle_num = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsSpindleVariable));
                    OnPropertyChanged(nameof(IsSpindleReversible));
                    OnPropertyChanged(nameof(RPMOverrideDisabled));
                }
            }
        }
        public EnumFlags<SpindleState> SpindleState { get; private set; } = new EnumFlags<SpindleState>(GCode.SpindleState.Off);

        public bool IsSpindleVariable { get { return Spindles.Count > 0 ? Spindles[_spindle_num].Variable : GrblInfo.HasVariableSpindle; } }
        public bool IsSpindleReversible { get { return Spindles.Count > 0 ? Spindles[_spindle_num].Direction : GrblInfo.HasReversableSpindle; } }

        #endregion

        #region A - Spindle, Coolant and Tool change status

        public bool Mist
        {
            get { return _mist; }
            set
            {
                if (_mist != value)
                {
                    _mist = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool Flood
        {
            get { return _flood; }
            set
            {
                if (_flood != value)
                {
                    _flood = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsToolChanging
        {
            get { return _toolChange; }
            set
            {
                if (_toolChange != value)
                {
                    _toolChange = value;
                    OnPropertyChanged();
                }
            }
        }

        #endregion

        #region FS - Feed and Speed (RPM)

        public double FeedRate { get { return _feedrate; } private set { _feedrate = value; OnPropertyChanged(); } }
        public double ProgrammedRPM
        {
            get { return _rpm; }
            set {
                if (_rpm != value)
                {
                    _rpm = value;
                    OnPropertyChanged();

                    if (_rpm != 0d)
                        _rpmInput = _rpm / (RPMOverride / 100d);
                    else if (!IsGrblHAL && (_a == "S" || _a == "C")) // Hack for legacy Grbl no informing about spindle going off
                    {
                        _a = "";
                        SpindleState.Value = GCode.SpindleState.Off;
                    }

                    if (double.IsNaN(ActualRPM))
                    {
                        _rpmDisplay = _rpm == 0d ? _rpmInput : _rpm;
                        OnPropertyChanged(nameof(RPM));
                    }
                }
            }
        }
        public double ActualRPM
        {
            get { return _rpmActual; }
            private set
            {
                if (_rpmActual != value)
                {
                    _rpmActual = value;
                    OnPropertyChanged();
                    if (!double.IsNaN(ActualRPM))
                    {
                        _rpmDisplay = _rpmActual == 0d ? _rpmInput : _rpmActual;
                        OnPropertyChanged(nameof(RPM));
                    }
                }
            }
        }
        public double RPM {
            get { return _rpmDisplay; }
            set { _rpmDisplay = _rpmInput = value; OnPropertyChanged(); }
        }

        public int PWM { get { return _pwm; } private set { _pwm = value; OnPropertyChanged(); } }
        #endregion

        #region Ov - Feed and spindle overrides

        public double FeedOverride { get { return _feedOverride; } private set { _feedOverride = value; OnPropertyChanged(); } }
        public bool FeedOverrideDisabled { get { return _feedOverrideDisabled; } private set { _feedOverrideDisabled = value; OnPropertyChanged(); } }
        public double RapidsOverride { get { return _rapidsOverride; } private set { _rapidsOverride = value; OnPropertyChanged(); } }
        public double RPMOverride { get { return _rpmOverride; } private set { _rpmOverride = value; OnPropertyChanged(); } }
        public bool RPMOverrideDisabled { get { return _rpmOverrideDisabled || !IsSpindleReversible; } private set { _rpmOverrideDisabled = value; OnPropertyChanged(); } }
        public bool FeedHoldDisabled { get { return _feedHoldDisabled; } private set { _feedHoldDisabled = value; OnPropertyChanged(); } }

        #endregion

        #region Ov - Buffer information

        public int PlanBufferSize { get { return GrblInfo.PlanBufferSize; } }
        public int PlanBufferAvailable { get { return int.Parse(_pb_avail); } }

        public int RxBufferSize { get { return GrblInfo.SerialBufferSize; } }
        public int RxBufferAvailable { get { return int.Parse(_rxb_avail); } }

        #endregion

        public int MaterialId { get { return _materialId; } set { _materialId = value; OnPropertyChanged(); } }
        public string MaterialName { get { return _materialName; } private set { _materialName = value; OnPropertyChanged(); } }

        public int AuxInputValue { get { return _auxinValue; } private set { _auxinValue = value; OnPropertyChanged(); } }

        public bool Silent { get; set; } = false;
        public string Message
        {
            get { return _message == null ? string.Empty : _message; }
            set
            {
                if (_message != value)
                {
                    _message = value;
                    if(!Silent)
                        OnPropertyChanged();
                }
            }
        }

        public string ParserState
        {
            get { return _gc; }
            set
            {
                _gc = value;
                if (GrblParserState.WorkOffset != _wcs)
                    WorkCoordinateSystem = GrblParserState.WorkOffset;
                if (GrblParserState.Tool != _tool)
                    Tool = GrblParserState.Tool;
                if (GrblParserState.LatheMode != _latheMode)
                    LatheMode = GrblParserState.LatheMode;
                if (GrblParserState.IsActive("G51") != null)
                    Set("Sc", GrblParserState.IsActive("G51"));
                if (GrblState.State != GrblStates.Check)
                {
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsG92Active));
                    OnPropertyChanged(nameof(IsToolOffsetActive));
                }
            }
        }

        public bool IsParserStateLive { get { return _isParserStateLive; } set { _isParserStateLive = value; OnPropertyChanged(); } }
        public bool SysCommandsAlwaysAvailable { get; private set; }

        #endregion

        public bool SetGRBLState(string newState, int substate, bool force)
        {
            GrblStates newstate = _grblState.State;

            Enum.TryParse(newState, true, out newstate);

            if (newstate != _grblState.State || substate != _grblState.Substate || force)
            {
                bool checkChanged = _grblState.State == GrblStates.Check || newstate == GrblStates.Check;
                bool sleepChanged = _grblState.State == GrblStates.Sleep || newstate == GrblStates.Sleep;
                bool alarmChanged = _grblState.State == GrblStates.Alarm || newstate == GrblStates.Alarm;
                bool holdChanged = _grblState.State == GrblStates.Hold || newstate == GrblStates.Hold;

                if (_grblState.State == GrblStates.Door && newstate != GrblStates.Door)
                    Message = string.Empty;

                if (newstate == GrblStates.Alarm && substate > 0)
                    _grblState.LastAlarm = substate;

                _grblState.State = newstate;
                _grblState.Substate = substate;

                //                force = true;

                switch (_grblState.State)
                {

                    case GrblStates.Run:
                        _grblState.Color = Colors.LightGreen;
                        break;

                    case GrblStates.Alarm:
                        _grblState.Color = Colors.Red;
                        break;

                    case GrblStates.Jog:
                        _grblState.Color = Colors.Yellow;
                        break;

                    case GrblStates.Tool:
                        _grblState.Color = Colors.LightSalmon;
                        break;

                    case GrblStates.Hold:
                        _grblState.Color = Colors.LightSalmon;
                        break;

                    case GrblStates.Door:
                        _grblState.Color = _grblState.Substate == 0 ? Colors.LightSalmon :(_grblState.Substate == 1 ? Colors.Red : Colors.Beige);
                        break;

                    case GrblStates.Home:
                    case GrblStates.Sleep:
                        _grblState.Color = Colors.LightSkyBlue;
                        break;

                    case GrblStates.Check:
                        _grblState.Color = Colors.White;
                        break;

                    default:
                        _grblState.Color = Colors.White;
                        break;
                }

                OnPropertyChanged(nameof(GrblState));

//                CanReset = canReset();

                if (checkChanged || force)
                    OnPropertyChanged(nameof(IsCheckMode));

                if (sleepChanged || force)
                    OnPropertyChanged(nameof(IsSleepMode));

                if (alarmChanged || holdChanged || force)
                {
                    OnPropertyChanged(nameof(IsGCLock));
                    OnPropertyChanged(nameof(GcodeCommandsAllowed));
                    OnPropertyChanged(nameof(SystemCommandsAllowed));
                }

                if (newstate == GrblStates.Sleep)
                    Message += ", " + "<Reset> to continue";
                else if (newstate == GrblStates.Alarm)
                {
                    if (substate == 11)
                        HomedState = HomedState.NotHomed;
                }
            }

            return force;
        }

        public void SetGrblError(int error)
        {
            GrblError = error;
            Message = error == 0 ? string.Empty : GrblErrors.GetMessage(error.ToString());
        }

        public void ParseGCStatus(string data)
        {
            if (GrblParserState.Process(data) && GrblParserState.IsLoaded) {
                ParserState = data.Substring(4).TrimEnd(']');
                FeedOverrideDisabled = ParserState.Contains("M50");
                RPMOverrideDisabled = ParserState.Contains("M51");
                FeedHoldDisabled = ParserState.Contains("M53");
            }
        }

        public bool ParseProbeStatus(string data)
        {
            string[] values = data.TrimEnd(']').Split(':');
            if (values.Length == 3 && ProbePosition.Parse(values[1]))
            {
                IsProbeSuccess = values[2] == "1";
                for (int i = 0; i < GrblInfo.NumAxes; i++)
                    GrblWorkParameters.ProbePosition.Values[i] = ProbePosition.Values[i];
            }
            else
                IsProbeSuccess = false;

            return IsProbeSuccess && values.Length == 3;
        }

        public void ParseHomedStatus(string data)
        {
            string[] values = data.TrimEnd(']').Split(':');
            if (values.Length == 3 && HomePosition.Parse(values[1]))
            {
                AxisHomed.Value = (AxisFlags)int.Parse(values[2]);
                for (int i = 0; i < GrblInfo.NumAxes; i++)
                {
                    if(!AxisHomed.Value.HasFlag(GrblInfo.AxisIndexToFlag(i)))
                        HomePosition.Values[i] = double.NaN;
                }
            }
        }

        public bool ParseStatus(string data)
        {
            bool changed, wco_present = data.Contains("|WCO:");
            int rti = data.Contains("|WCO:") || data.Contains("|MPG:") ? 1 : (data.Contains("|Ov:") ? 2 : 0);

            if ((changed = (_rtState[rti] != data) || _grblState.State == GrblStates.Unknown)) {

                bool pos_changed = false;
                string[] elements = data.TrimEnd('>').Split('|');

                _rtState[rti] = data;

                if (elements.Length > 1)
                {
                    string[] pair = elements[0].Split(':');
                    SetGRBLState(pair[0].Substring(1), pair.Count() == 1 ? -1 : int.Parse(pair[1]), false);

                    for (int i = elements.Length - 1; i > 0; i--)
                    {
                        pair = elements[i].Split(':');

                        if (pair.Length == 2 && Set(pair[0], pair[1]))
                            pos_changed = true;
                    }

                    if (!data.Contains("|Pn:"))
                        Set("Pn", string.Empty);

                    if (pos_changed)
                    {
                        if(_isMPos)
                        {
                            if (has_wco)
                                Position.Set(MachinePosition - WorkPositionOffset);
                            else
                                Position.Set(MachinePosition);
                        }
                        else
                        {
                            if (has_wco)
                                MachinePosition.Set(WorkPosition + WorkPositionOffset);
                            Position.Set(WorkPosition);
                        }
                    }
                }
            }

            return changed;
        }

        private bool canReset ()
        {
            return !(GrblState.State == GrblStates.Door || (GrblState.State == GrblStates.Alarm && GrblState.Substate == 11) || Signals.Value.HasFlag(Core.Signals.EStop));
        }

        private bool Set(string parameter, string value)
        {
            bool pos_changed = false;

            switch (parameter)
            {
                case "MPos":
                    if ((pos_changed = _MPos != value))
                    {
                        if (!_isMPos)
                            IsMachinePosition = true;
                        _MPos = value;
                        MachinePosition.Parse(_MPos);
                    }
                    break;

                case "WPos":
                    if ((pos_changed = _WPos != value))
                    {
                        if (_isMPos)
                            IsMachinePosition = false;
                        _WPos = value;
                        WorkPosition.Parse(_WPos);
                    }
                    break;

                case "WCO":
                    if ((pos_changed = _wco != value))
                    {
                        _wco = value;
                        has_wco = true;
                        WorkPositionOffset.Parse(value);
                    }
                    OnWCOUpdated?.Invoke(_wco);
                    break;

                case "A":
                    if (_a != value)
                    {
                        _a = value;

                        if (_a == "")
                        {
                            Mist = Flood = IsToolChanging = false;
                            SpindleState.Value = GCode.SpindleState.Off;
                        }
                        else
                        {
                            Mist = value.Contains("M");
                            Flood = value.Contains("F");
                            IsToolChanging = value.Contains("T");
                            SpindleState.Value = value.Contains("S") ? GCode.SpindleState.CW : (value.Contains("C") ? GCode.SpindleState.CCW : GCode.SpindleState.Off);
                        }
                    }
                    break;

                case "WCS":
                    if (_wcs != value)
                        WorkCoordinateSystem = GrblParserState.WorkOffset = value;
                    break;

                case "Bf":
                    string[] buffers = value.Split(',');
                    if(buffers[0] != _pb_avail)
                    {
                        _pb_avail = buffers[0];
                        OnPropertyChanged(nameof(PlanBufferAvailable));
                    }
                    if (buffers[1] != _rxb_avail)
                    {
                        _rxb_avail = buffers[1];
                        OnPropertyChanged(nameof(RxBufferAvailable));
                    }
                    break;

                case "Ln":
                    LineNumber = int.Parse(value);
                    break;

                case "FS":
                    if (_fs != value)
                    {
                        _fs = value;
                        if (_fs == string.Empty)
                        {
                            FeedRate = ProgrammedRPM = 0d;
                            if (!double.IsNaN(ActualRPM))
                                ActualRPM = 0d;
                        }
                        else try
                        {
                            double[] values = dbl.ParseList(_fs);
                            if (_feedrate != values[0])
                                FeedRate = values[0];
                            if (_rpm != values[1])
                                ProgrammedRPM = values[1];
                            if (values.Length > 2 && _rpmActual != values[2])
                                ActualRPM = values[2];
                        }
                        catch { }
                    }
                    break;

                case "F":
                    if (_fs != value)
                    {
                        _fs = value;
                        if (_fs == string.Empty)
                        {
                            FeedRate = ProgrammedRPM = 0d;
                            if (!double.IsNaN(ActualRPM))
                                ActualRPM = 0d;
                        }
                        else
                            FeedRate = dbl.Parse(_fs);
                    }
                    break;

                case "FW":
                    Firmware = value;
                    break;

                case "PWM":
                    PWM = int.Parse(value);
                    break;

                case "P":
                    if (_probe != value)
                    {
                        var state = value.Split(',');
                        Probe = int.Parse(state[0]);
                        if(state.Count() > 1)
                        {
                            // Set protection status
                        }
                    }
                    break;

                case "Pn":
                    if (_pn != value)
                    {
                        bool isCycleStart = value.Contains('S') && !_pn.Contains('S');

                        _pn = value;

                        if (!IgnoreNextCycleStart)
                        {
                            if (isCycleStart && !_pn.Contains('H') && (GrblState.State == GrblStates.Idle || GrblState.State == GrblStates.Tool))
                                OnCycleStart?.Invoke(this, EventArgs.Empty);
                        } else
                            IgnoreNextCycleStart = false;

                        int s = 0;
                        foreach (char c in _pn)
                        {
                            int i = GrblInfo.SignalLetters.IndexOf(c);
                            if (i >= 0)
                                s |= (1 << i);
                        }
                        Signals.Value = (Signals)s;
                        if(Signals.Value.HasFlag(Core.Signals.EStop) && !OptionalSignals.Value.HasFlag(Core.Signals.EStop))
                            OptionalSignals.Value |= Core.Signals.EStop;
//                        CanReset = canReset();
                    }
                    break;

                case "Ov":
                    if (_ov != value)
                    {
                        _ov = value;
                        if (_ov == string.Empty)
                            FeedOverride = RapidsOverride = RPMOverride = 100d;
                        else try
                        {
                            double[] values = dbl.ParseList(_ov);
                            if (_feedOverride != values[0])
                                FeedOverride = values[0];
                            if (_rapidsOverride != values[1])
                                RapidsOverride = values[1];
                            if (_rpmOverride != values[2])
                                RPMOverride = values[2];
                        }
                        catch { }
                    }
                    break;

                case "S":
                    if(_spindle != value)
                    {
                        _spindle = value;
                        try
                        {
                            SpindleNum = int.Parse(value);
                        }
                        catch { };
                    }
                    break;

                case "Sc":
                    if (_sc != value)
                    {
                        int s = 0;
                        foreach (char c in value)
                        {
                            int i = GrblInfo.AxisLetterToIndex(c);
                            if (i >= 0)
                                s |= (1 << i);
                        }
                        AxisScaled.Value = (AxisFlags)s;
                        Scaling = value;
                    }
                    break;

                case "Fan":
                    if (_fans != value)
                    {
                        _fans = value;
                        try
                        {
                            Fan0 = (int.Parse(value) & 0x1) == 1;
                        }
                        catch { };
                    }
                    break;

                case "SD":
                    if (value != "Pending")
                    {
                        var opts = value.Split(',');
                        if (opts.Length == 1)
                        {
                            SDState mntstate;
                            if(Enum.TryParse(opts[0], out mntstate))
                                SDCardMountStatus = mntstate;
                        }
                        else
                        {
                            value = string.Format(LibStrings.FindResource("SdStreamComplete"), opts[0]);
                            if (SDCardStatus != value)
                                Message = SDCardStatus = value;
                            if (IsSDCardJob && !JobTimer.IsRunning && GrblState.State == GrblStates.Run)
                                JobTimer.Start();
                        }
                    }
                    break;

                case "T":
                    if (_tool != value)
                        Tool = value == "0" ? GrblConstants.NO_TOOL : value;
                    break;

                case "TLR":
                    IsTloReferenceSet = value != "0";
                    break;

                case "MPG":
                    GrblInfo.MPGMode = _grblState.MPG = value == "1";
                    IsMPGActive = _grblState.MPG;
                    if (IsMPGActive == false && AutoReportingEnabled)
                    {
                        AutoReportingEnabled = false;
                        Comms.com.WriteByte(GrblConstants.CMD_AUTO_REPORTING_TOGGLE);
                    }
                    break;

                case "H":
                    if (_h != value)
                    {
                        _h = value;
                        var hs = _h.Split(',');
                        HomedState = hs[0] == "1" ? HomedState.Homed : (GrblState.State == GrblStates.Alarm && GrblState.Substate == 11 ? HomedState.NotHomed : HomedState.Unknown);
                    }
                    break;

                case "D":
                    _d = value;
                    LatheMode = GrblParserState.LatheMode = value == "0" ? LatheMode.Radius : LatheMode.Diameter;
                    break;

                case "$C":
                    SysCommandsAlwaysAvailable = value != "0";
                    break;

                case "AR":
                    AutoReportingEnabled = true;
                    AutoReportInterval = value == string.Empty ? 0 : int.Parse(value);
                    break;

                case "THC":
                    {
                        var values = value.Split(',');

                        if (_thcv != values[0])
                        {
                            _thcv = values[0];
                            THCVoltage = dbl.Parse(_thcv);
                        }

                        value = values.Length > 1 ? values[1] : "";

                        if (_thcs != value)
                        {
                            _thcs = value;

                            int s = 0;
                            foreach (char c in _thcs)
                            {
                                int i = GrblConstants.THCSIGNALS.IndexOf(c);
                                if (i >= 0)
                                    s |= (1 << i);
                            }
                            THCSignals.Value = (THCSignals)s;
                        }
                    }
                    break;

                case "Enc":
                    {
                        var enc = value.Split(',');
                        OverrideEncoderMode = (GrblEncoderMode)int.Parse(enc[0]);
                    }
                    break;

                case "In":
                    AuxInputValue = int.Parse(value);
                    break;
            }

            return pos_changed;
        }

        private bool DataIsEnumeration (string data)
        {
            return data.StartsWith("[SETTING:") || data.StartsWith("[ERRORCODE:") || data.StartsWith("[ALARMCODE:") || data.StartsWith("[SETTINGGROUP:") || data.StartsWith("[SETTINGDESCR:");
        }

        public void DataReceived(string data)
        {
            if (data.Length == 0)
                return;

            if(SuspendProcessing)
            {
                OnResponseReceived?.Invoke(data);
                return;
            }

            bool stateChanged = true, inAlarm = GrblState.State == GrblStates.Alarm;

            if (data.First() == '<')
            {
                stateChanged = ParseStatus(data);

                OnRealtimeStatusProcessed?.Invoke(data);
            }
            else if (data.StartsWith("ALARM"))
            {
                string[] alarm = data.Split(':');

                SetGRBLState("Alarm", alarm.Length == 2 ? int.Parse(alarm[1]) : -1, false);
            }
            else if (data.First() == '[')
            {
                int sep = data.IndexOf(':');
                if(sep > 1) switch (data.Substring(1, sep - 1))
                {
                    case "PRB":
                        ParseProbeStatus(data);
                        break;

                    case "GC":
                        ParseGCStatus(data);
                        break;

                    case "TLR":
                        TloReference = dbl.Parse(data.Substring(5).TrimEnd(']'));
                        break;

                    case "TLR@":
                        GrblWorkParameters.Toolsetter.Parse(data.Substring(6).TrimEnd(']'));
                        break;

                    case "TLO":
                        // Workaround for legacy grbl, it reports only one offset...
                        ToolOffset.SuspendNotifications = true;
                        ToolOffset.Z = double.NaN;
                        ToolOffset.SuspendNotifications = false;
                        // End workaround

                        ToolOffset.Parse(data.Substring(5).TrimEnd(']'));

                        // Workaround for legacy grbl, copy X offset to Z (there is no info available for which axis...)
                        if (double.IsNaN(ToolOffset.Z))
                        {
                            ToolOffset.Z = ToolOffset.X;
                            ToolOffset.X = ToolOffset.Y = 0d;
                            OnPropertyChanged(nameof(IsToolOffsetActive));
                        }

                        GrblWorkParameters.ToolLengtOffset.Z = ToolOffset.Z;
                        // End workaround
                        break;

                    case "HOME":
                        ParseHomedStatus(data);
                        break;

                    case "CWD":
                        FsCwd = data.Substring(sep + 1).TrimEnd(']');
                        break;

                    case "MSEL":
                        var p = data.Substring(sep + 1).TrimEnd(']').Split('|');
                        MaterialId = int.Parse(p[0]);
                        MaterialName = p[1];
                        Message = string.Format("Material: {0} - {1}", MaterialId, MaterialName);
                        break;

                    case "MSG":
                        var msg = data.Substring(5).Trim().TrimEnd(']');
                        if (msg == "'$H'|'$X' to unlock")
                            Message = LibStrings.FindResource(GrblInfo.IsGrblHAL ? "ContUnlock" : "ContHomeUnlock");
                        else if (GrblState.State == GrblStates.Alarm && msg != "Caution: Unlocked")
                        {
                            switch(GrblState.Substate)
                            {
                                case 10:
                                    if (GrblSettings.GetInteger(grblHALSetting.UnlockAfterEStop) != 0)
                                    {
                                        msg = "Emergecy stop";
                                        _message = LibStrings.FindResource("ContClearResetUnlock");
                                    }
                                    break;
                                case 11:
                                    _message = LibStrings.FindResource("ContHome");
                                    break;

                                default:
                                    _message = LibStrings.FindResource("ContResetUnlock");
                                    break;
                            }
                            Message = (msg == "Reset to continue" ? string.Empty : msg + ", ") + _message;
                        }
                        else
                            Message = msg;
                            if (msg == "Pgm End")
                            {
                                ProgramEnd = true;
                                if (IsSDCardJob)
                                    IsJobRunning = false;
                            }
                            else if (msg == "Stop")
                                OnStop?.Invoke(this, EventArgs.Empty);
                            break;
                }
            }
            else if (data.ToLower().StartsWith("grbl"))
            {
                if(Poller != null)
                    Poller.SetState(0);
                _grblState.State = GrblStates.Unknown;
                var msg = Message;
                GrblReset = true;
                IsJobRunning = false;
                OnGrblReset?.Invoke(data);
                Message = msg;
                _reset = false;
                OnPropertyChanged(nameof(IsCheckMode));
                OnPropertyChanged(nameof(IsSleepMode));
                if (IsReady && AutoReportingEnabled)
                {
                    AutoReportingEnabled = false;
                    Comms.com.WriteByte(GrblConstants.CMD_AUTO_REPORTING_TOGGLE);
                }
            }
            else if (_grblState.State != GrblStates.Jog)
            {
                if (data == "ok")
                    OnCommandResponseReceived?.Invoke(data);
                else
                {
                    if (data.StartsWith("error:"))
                    {
                        try
                        {
                            SetGrblError(int.Parse(data.Substring(6)));
                        }
                        catch
                        {
                        }
                        OnCommandResponseReceived?.Invoke(data);
                    }
                    else if (!data.StartsWith("?"))
                    {
                        //                 Message = data; //??
                    }
                }
            }

            if (!inAlarm && GrblState.State == GrblStates.Alarm) {
                Message = GrblAlarms.GetMessage(_grblState.Substate.ToString());
                ResponseLog.Add(string.Format("Alarm:{0} - {1}", _grblState.Substate, Message));
            }
            else if (ResponseLogVerbose || !(data.First() == '<' || data.First() == '$' || data.First() == 'o' || (data.First() == '[' && (data.StartsWith("[GC") || DataIsEnumeration(data)))) || data.StartsWith("error"))
            {
                if (!(data.First() == '<' && ResponseLogFilterRT))
                {
                    if (data.StartsWith("error:"))
                    {
                        var msg = GrblErrors.GetMessage(data.Substring(6));
                        ResponseLog.Add(data + (msg == data ? "" : " - " + msg));
                    }
                    else if (data == "ok" ? !ResponseLogFilterOk : stateChanged || ResponseLogShowRTAll)
                        ResponseLog.Add(data);

                    if (ResponseLog.Count > 200)
                        ResponseLog.RemoveAt(0);
                }
            }

            OnResponseReceived?.Invoke(data);
        }
    }
}

