namespace NetSim.Core.Simulation;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Step 19: the two kinds of ARP message. The numbers are the official ones - a real ARP message carries 1 or 2 in its
// "operation" field.
// "enum" = a fixed list of named choices
public enum ArpOperation
{
    Request = 1,   // the QUESTION, sent to everyone: "who has this IP address? tell me"
    Reply = 2,     // the ANSWER, sent only to the one who asked: "that IP address is mine - here is my MAC address"
}
