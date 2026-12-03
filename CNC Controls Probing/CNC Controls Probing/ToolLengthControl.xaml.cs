/*
 * ToolLengthControl.cs - part of CNC Probing library
 *
 * v0.46 / 2025-01-23 / Io Engineering (Terje Io)
 *
 */

/*

Copyright (c) 2020-2026, Io Engineering (Terje Io)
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

using System.Windows;
using System.Windows.Controls;
using CNC.Core;
using CNC.GCode;

namespace CNC.Controls.Probing
{
    /// <summary>
    /// Interaction logic for ToolLengthControl.xaml
    /// </summary>
    public partial class ToolLengthControl : UserControl, IProbeTab
    {
        private Position g59_3 = null;
        private bool probeFixture = false;
        private AxisFlags toolAxis, otherAxes;

        public ToolLengthControl()
        {
            InitializeComponent();
        }
        public ProbingType ProbingType { get { return ProbingType.ToolLength; } }

        public void Activate(bool activate)
        {
            var probing = DataContext as ProbingViewModel;

            if (activate)
            {
                probing.Instructions = string.Empty;
                probing.ProbeFixture = probeFixture;
                if (!probing.Grbl.IsParserStateLive)
                    probing.Grbl.ExecuteCommand(probing.Grbl.IsGrblHAL ? GrblConstants.CMD_GETPARSERSTATE : GrblConstants.CMD_GETNGCPARAMETERS);
            } else {
                probeFixture = probing.ProbeFixture;
                probing.ProbeFixture = false;
            }
        }

        public void Start(bool preview = false)
        {
            var probing = DataContext as ProbingViewModel;

            if (!probing.ValidateInput(true))
                return;

            if (probing.ProbeFixture && !probing.Grbl.AxisHomed.Value.HasFlag(AxisFlags.X | AxisFlags.Y | AxisFlags.Z))
            {
                MessageBox.Show((string)FindResource("InitFailed"), "Probing");
                return;
            }

            if (!probing.VerifyProbe())
                return;

            if (!probing.Program.Init(AppConfig.Settings.Probing.CheckProbeStatus || !probing.ProbeFixture))
                return;

            toolAxis = GrblInfo.AxisIndexToFlag(probing.Axis);
            otherAxes = AxisFlags.None;
            for (int axis = 0; axis <= GrblConstants.Z_AXIS; axis++)
            {
                if(axis != probing.Axis)
                    otherAxes |= GrblInfo.AxisIndexToFlag(axis);
            }

            probing.Program.Add(string.Format("G91F{0}", probing.ProbeFeedRate.ToInvariantString()));

            if (probing.ProbeFixture)
            {
                g59_3 = new Position(GrblWorkParameters.GetCoordinateSystem("G59.3"));
                double tmp = g59_3.Values[probing.Axis];
                g59_3.Values[probing.Axis] = System.Math.Min(probing.Grbl.HomePosition.Values[probing.Axis], g59_3.Values[probing.Axis]);
                probing.Program.AddRapidToMPos(probing.Grbl.HomePosition, toolAxis);
                probing.Program.AddRapidToMPos(g59_3, otherAxes);
                probing.Program.AddRapidToMPos(g59_3, toolAxis);
                g59_3.Values[probing.Axis] = tmp;
            }
            probing.Program.AddProbingAction(toolAxis, true);
            probing.Program.Execute(true);
            OnCompleted();
        }

        public void Stop()
        {
            (DataContext as ProbingViewModel).Program.Cancel();
        }

        private void OnCompleted()
        {
            bool ok = true;
            var probing = DataContext as ProbingViewModel;

            if ((ok = probing.IsSuccess && probing.Positions.Count == 1))
            {
                Position pos = new Position(probing.Positions[0]);

                //if (probing.HasToolTable)
                //    probing.Grbl.ExecuteCommand(string.Format("G43H{0}{1}", probing.Tool, probing.Positions[0].ToString(AxisFlags.Z)));
                //else
                if (probing.ReferenceToolOffset)
                {
                    probing.TloReference = pos.Values[probing.Axis];
                    probing.Grbl.ExecuteCommand("G49"); // clear tool offset
                }

                if (probing.AddAction)
                {
                    ok = probing.GotoMachinePosition(pos, toolAxis);

                    if (probing.ProbeFixture)
                        pos.Values[probing.Axis] = probing.FixtureHeight;
                    else
                        pos.Values[probing.Axis] = probing.WorkpieceHeight + probing.TouchPlateHeight;

                    if (probing.CoordinateMode == ProbingViewModel.CoordMode.G92)
                        probing.WaitForResponse("G92" + pos.ToString(toolAxis));
                    else
                        probing.WaitForResponse(string.Format("G10L20P{0}{1}", probing.CoordinateSystem, pos.ToString(toolAxis)));
                }
                else if(!probing.ReferenceToolOffset)
                {
                    double tlo = pos.Values[probing.Axis];

                    if (!probing.ProbeFixture)
                    {
                        if (!double.IsNaN(probing.TloReference))
                            tlo -= probing.TloReference;
                    }
                    else if ((ok = probing.WaitForWcoUpdate() && probing.WaitForResponse(GrblConstants.CMD_GETNGCPARAMETERS)))
                    {
                        //if (GrblInfo.Build < 20260921 ? probing.Grbl.IsTloReferenceSet : GrblWorkParameters.Toolsetter.IsAt(pos))
                        //{
                        //    tlo = tlo - probing.TloReference;
                        //    probing.StartPosition.Values[probing.Axis] += tlo;
                        //}
                        //else
                        {
                            // set tool offset to machine bed or toolsetter top
                            tlo = tlo - (probing.Grbl.WorkPositionOffset.Values[probing.Axis] - probing.Grbl.ToolOffset.Values[probing.Axis]) - probing.FixtureHeight;
                        }
                    }

                    if (ok)
                    {
                        pos.Values[probing.Axis] = tlo;
                        probing.Grbl.ExecuteCommand("G43.1" + pos.ToString(toolAxis));
                    }
                }

                //if (probing.Tool != "0")
                //    probing.Grbl.ExecuteCommand(string.Format("G10L11P{0}{1}", probing.Tool, probing.Positions[0].ToString(AxisFlags.Z)));

                // Go back to origin
                if (probing.ProbeFixture) {
                    probing.GotoMachinePosition(probing.Grbl.HomePosition, toolAxis);
                    probing.GotoMachinePosition(probing.StartPosition, otherAxes);
                }
                probing.GotoMachinePosition(probing.StartPosition, toolAxis);
            }

            if (probing.ReferenceToolOffset)
            {
                probing.ReferenceToolOffset = !ok;
                probing.Grbl.ExecuteCommand("$TLR"); // Set tool length offset reference in controller
                GrblWorkParameters.Get();
            }

            if (!probing.Grbl.IsParserStateLive) {
                if(GrblInfo.IsGrblHAL)
                    probing.Grbl.ExecuteCommand(GrblConstants.CMD_GETPARSERSTATE);
                else
                    GrblParserState.Get(true);
            }

            probing.Program.End((string)FindResource(ok ? "ProbingCompleted" : "ProbingFailed"), probing.Positions.Count != 1);
            probing.Program.OnCompleted?.Invoke(ok);
        }

        private void clearToolOffset_Click(object sender, RoutedEventArgs e)
        {
            var model = DataContext as ProbingViewModel;
            model.ReferenceToolOffset = model.CanReferenceToolOffset && !(model.Grbl.IsTloReferenceSet && !double.IsNaN(model.Grbl.TloReference));
            model.Grbl.ExecuteCommand("G49");
            if(!model.Grbl.IsParserStateLive) {
                if(GrblInfo.IsGrblHAL)
                    model.Grbl.ExecuteCommand(GrblConstants.CMD_GETPARSERSTATE);
                else
                    GrblParserState.Get(true);
            }
        }
        private void start_Click(object sender, RoutedEventArgs e)
        {
            Start();
        }

        private void stop_Click(object sender, RoutedEventArgs e)
        {
            Stop();
        }
    }
}
