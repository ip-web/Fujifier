/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using Fujify.Services.Camera;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraLevelMathTests
{
    private const double G = 9.81;

    [Fact]
    public void UprightPortrait_IsLevel()
    {
        double angle = CameraLevelMath.ComputeHorizonAngleDeg(0.0, G, 0.0);
        Assert.Equal(0.0, angle, 6);
    }

    [Theory]
    [InlineData(5.0)]
    [InlineData(15.0)]
    [InlineData(45.0)]
    [InlineData(90.0)]
    [InlineData(150.0)]
    public void ClockwiseRoll_ReturnsNegativeHorizonAngle(double rollDeg)
    {
        // Rolled clockwise by theta: gx = -g sin(theta), gy = g cos(theta).
        double theta = rollDeg * Math.PI / 180.0;
        double gx = -G * Math.Sin(theta);
        double gy = G * Math.Cos(theta);

        double angle = CameraLevelMath.ComputeHorizonAngleDeg(gx, gy, 0.0);

        Assert.True(angle < 0.0, $"expected a negative angle for a clockwise roll, got {angle}");
        if (rollDeg <= 90.0)
        {
            Assert.Equal(-rollDeg, angle, 6);
        }
    }

    [Theory]
    [InlineData(5.0)]
    [InlineData(30.0)]
    [InlineData(90.0)]
    public void CounterClockwiseRoll_ReturnsPositiveHorizonAngle(double rollDeg)
    {
        // Rolled counter-clockwise by theta: gx = +g sin(theta), gy = g cos(theta).
        double theta = rollDeg * Math.PI / 180.0;
        double gx = G * Math.Sin(theta);
        double gy = G * Math.Cos(theta);

        double angle = CameraLevelMath.ComputeHorizonAngleDeg(gx, gy, 0.0);

        Assert.True(angle > 0.0, $"expected a positive angle for a counter-clockwise roll, got {angle}");
        Assert.Equal(rollDeg, angle, 6);
    }

    [Fact]
    public void ClockwiseTilt_SignMatchesHorizonNotDevice()
    {
        // Right side down (gx < 0) must rotate the HUD line counter-clockwise on screen
        // (negative Avalonia RotateTransform.Angle) so it stays parallel to the horizon.
        double angle = CameraLevelMath.ComputeHorizonAngleDeg(-2.5, 9.5, 0.0);
        Assert.InRange(angle, -90.0, -0.1);
    }

    [Theory]
    [InlineData(90.0)]
    [InlineData(270.0)]
    public void Landscape_CompensatesDisplayRotation(double rotationDeg)
    {
        // Top of the phone to the left: the sensor x axis points up, so gx = +9.81, gy = 0.
        double gx = rotationDeg == 90.0 ? G : -G;
        double angle = CameraLevelMath.ComputeHorizonAngleDeg(gx, 0.0, rotationDeg);
        Assert.Equal(0.0, angle, 6);
    }

    [Fact]
    public void UpsideDownPortrait_CompensatesDisplayRotation()
    {
        // Phone upside down (rotation 180): gy = -9.81, gx = 0.
        double angle = CameraLevelMath.ComputeHorizonAngleDeg(0.0, -G, 180.0);
        Assert.Equal(0.0, angle, 6);
    }

    [Theory]
    [InlineData(0.0, 0.0, G)]
    [InlineData(90.0, G, 0.0)]
    [InlineData(180.0, 0.0, -G)]
    [InlineData(270.0, -G, 0.0)]
    public void LevelPhone_ReadsZeroInEveryDisplayRotation(double displayRotationDeg, double gx, double gy)
    {
        // Same level phone held in portrait, landscape with the top to the left, upside down and
        // landscape with the top to the right. The display rotation must cancel the sensor axes.
        double angle = CameraLevelMath.ComputeHorizonAngleDeg(gx, gy, displayRotationDeg);
        Assert.Equal(0.0, angle, 6);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(90.0)]
    [InlineData(180.0)]
    [InlineData(270.0)]
    public void ClockwiseScreenTilt_KeepsNegativeSignInEveryDisplayRotation(double displayRotationDeg)
    {
        // Tilt the phone clockwise by theta in screen space: the sensor angle becomes
        // displayRotation - theta because the sensor axes sit displayRotation degrees ahead of the screen.
        const double theta = 7.0;
        double sensorDeg = displayRotationDeg - theta;
        double rad = sensorDeg * Math.PI / 180.0;

        double angle = CameraLevelMath.ComputeHorizonAngleDeg(G * Math.Sin(rad), G * Math.Cos(rad), displayRotationDeg);

        Assert.Equal(-theta, angle, 6);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(180.0, 180.0)]
    [InlineData(-180.0, -180.0)]
    [InlineData(360.0, 0.0)]
    [InlineData(540.0, 180.0)]
    [InlineData(-540.0, -180.0)]
    [InlineData(270.0, -90.0)]
    [InlineData(-270.0, 90.0)]
    public void NormalizeDeg_StaysWithinPlusMinus180(double input, double expected)
    {
        Assert.Equal(expected, CameraLevelMath.NormalizeDeg(input), 6);
    }

    [Fact]
    public void ComputeHorizonAngle_NormalizesAcrossWrap()
    {
        // Rolled beyond half a turn: a 200 degree clockwise roll folds into +160 degrees.
        double theta = 200.0 * Math.PI / 180.0;
        double angle = CameraLevelMath.ComputeHorizonAngleDeg(-G * Math.Sin(theta), G * Math.Cos(theta), 0.0);
        Assert.InRange(angle, -180.0, 180.0);
        Assert.Equal(160.0, angle, 6);

        // Display rotation also wraps the result into the canonical interval.
        double wrapped = CameraLevelMath.ComputeHorizonAngleDeg(0.0, G, -350.0);
        Assert.InRange(wrapped, -180.0, 180.0);
        Assert.Equal(-10.0, wrapped, 6);
    }

    [Fact]
    public void IosGravityMapping_MatchesAndroidConvention()
    {
        // CMDeviceMotion.Gravity is the negative of the Android reading; feeding -g.X, -g.Y
        // must reproduce the Android angle for the same physical device orientation.
        const double gxAndroid = 0.0;
        const double gyAndroid = G;
        const double gxIos = 0.0;
        const double gyIos = -G;

        double android = CameraLevelMath.ComputeHorizonAngleDeg(gxAndroid, gyAndroid, 0.0);
        double ios = CameraLevelMath.ComputeHorizonAngleDeg(-gxIos, -gyIos, 0.0);

        Assert.Equal(android, ios, 6);
        Assert.Equal(0.0, ios, 6);

        // Same equivalence for a tilted device.
        double theta = 12.0 * Math.PI / 180.0;
        double androidTilted = CameraLevelMath.ComputeHorizonAngleDeg(-G * Math.Sin(theta), G * Math.Cos(theta), 0.0);

        // CMDeviceMotion reports the opposite vector: g.X = +g sin(theta), g.Y = -g cos(theta).
        double iosGx = G * Math.Sin(theta);
        double iosGy = -G * Math.Cos(theta);
        double iosTilted = CameraLevelMath.ComputeHorizonAngleDeg(-iosGx, -iosGy, 0.0);

        Assert.Equal(androidTilted, iosTilted, 6);
        Assert.Equal(-12.0, iosTilted, 6);
    }

    [Fact]
    public void ShortestDeltaDeg_WrapsAroundHalfTurn()
    {
        Assert.Equal(10.0, CameraLevelMath.ShortestDeltaDeg(175.0, -175.0), 6);
        Assert.Equal(-10.0, CameraLevelMath.ShortestDeltaDeg(-175.0, 175.0), 6);
        Assert.Equal(20.0, CameraLevelMath.ShortestDeltaDeg(10.0, 30.0), 6);
    }
}