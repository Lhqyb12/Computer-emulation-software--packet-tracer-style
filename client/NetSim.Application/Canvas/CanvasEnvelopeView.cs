using System;                    // Math
using NetSim.Core.Simulation;    // PacketKind

namespace NetSim.Application.Canvas;   // the "address" of this file: the Canvas part of the Application layer

// Step 26: one envelope to draw on a cable in the simulation mode - where it is now, and what kind of message it carries
// (its color). "sealed record" = a small class that only holds values
public sealed record CanvasEnvelopeView(CanvasPoint Position, PacketKind Kind);

// Step 26: the arithmetic of a moving envelope. "static class" = only shared methods, nobody builds one
public static class CanvasEnvelopeGeometry
{
    // Purpose:       Where an envelope is on its way from one device to the other.
    // Precondition:  receives from - the middle of the sending device; to - the middle of the receiving device;
    //                progress - how much of the way it went, 0 (just left) to 1 (arrived); a value outside is clamped.
    // Postcondition: returns the point on the straight line between them. The envelope speeds up at the start and slows
    //                down at the end ("ease in-out"), so its motion looks smooth.
    public static CanvasPoint PointAlong(CanvasPoint from, CanvasPoint to, double progress)
    {
        var t = Math.Clamp(progress, 0, 1);   // "Clamp" = not below 0 and not above 1

        // Ease in-out: slow - fast - slow. The curve 3t^2 - 2t^3 goes from 0 to 1 like t, but smoothly
        var eased = t * t * (3 - 2 * t);

        // The point that far along the line: the start, plus that part of the way to the end
        return new CanvasPoint(from.X + (to.X - from.X) * eased, from.Y + (to.Y - from.Y) * eased);
    }
}
