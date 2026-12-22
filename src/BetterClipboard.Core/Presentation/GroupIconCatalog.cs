namespace BetterClipboard.Core.Presentation;

public sealed record GroupIcon(string Glyph, string Name);

/// <summary>The icons a group can have, all from Segoe Fluent Icons, in the order the user sees them.</summary>
public static class GroupIconCatalog
{
    public static GroupIcon Default => All[0];

    public static IReadOnlyList<GroupIcon> All { get; } =
    [
        new("\uE734", "Star"), // a star outline
        new("\uEB51", "Heart"), // a heart outline
        new("\uE735", "Favorites"), // a filled star
        new("\uE8E1", "Liked"), // a thumbs-up
        new("\uE8DF", "Reviews"), // a thumbs-up next to a thumbs-down
        new("\uE7C1", "Flag"), // a flag
        new("\uE8EC", "Tag"), // a price tag
        new("\uE718", "Pin"), // a pushpin
        new("\uEC1B", "Badges"), // a badge shield
        new("\uEB95", "Certificates"), // a certificate with a ribbon
        new("\uF272", "Goals"), // a target with an arrow
        new("\uE8C9", "Important"), // an exclamation mark
        new("\uE781", "Urgent"), // a flashing siren
        new("\uE7BA", "Warning"), // a warning triangle
        new("\uE946", "Info"), // an i in a circle
        new("\uE9CE", "Questions"), // a question mark in a circle
        new("\uEA91", "Thoughts"), // a thought bubble
        new("\uE73E", "Done"), // a check mark
        new("\uEA39", "Rejected"), // an X in a circle
        new("\uECE4", "Blocked"), // a no-entry sign
        new("\uE728", "Watchlist"), // a star beside a list
        new("\uECAD", "Hot"), // a flame
        new("\uE945", "Quick"), // a lightning bolt
        new("\uF4A5", "Magic"), // sparkles
        new("\uEA24", "Beta"), // the Greek letter beta
        new("\uE787", "Calendar"), // a calendar
        new("\uEC92", "Schedule"), // a calendar with a clock
        new("\uE917", "Later"), // a clock
        new("\uEA8F", "Reminders"), // a bell
        new("\uE916", "Timers"), // a stopwatch
        new("\uE81C", "History"), // a clock with a back arrow
        new("\uE706", "Day"), // a sun
        new("\uE708", "Night"), // a moon
        new("\uF0E3", "Tasks"), // a clipboard with lines
        new("\uE9D5", "Checklists"), // a list with check marks
        new("\uE8FD", "Lists"), // a bulleted list
        new("\uE70B", "Notes"), // a sticky note
        new("\uE98F", "In progress"), // a traffic cone
        new("\uEF90", "Workflows"), // connected boxes
        new("\uE9F5", "Automation"), // two gears
        new("\uE895", "Sync"), // two circling arrows
        new("\uE821", "Work"), // a briefcase
        new("\uE838", "Projects"), // an open folder
        new("\uE8A5", "Documents"), // a page
        new("\uE8B7", "Folder"), // a folder
        new("\uEC25", "Personal"), // a folder with a person
        new("\uE7B8", "Archive"), // a storage box
        new("\uF012", "Compressed"), // a zipped file
        new("\uE723", "Attachments"), // a paperclip
        new("\uEA90", "PDFs"), // a PDF file
        new("\uE8A6", "Confidential"), // a page with a lock
        new("\uF28B", "Approved"), // a page with a check badge
        new("\uEF3F", "Signatures"), // a signature pad
        new("\uE8FE", "Scans"), // a scanner
        new("\uE70F", "Drafts"), // a pencil
        new("\uEDFB", "Writing"), // a fountain pen nib
        new("\uE9B1", "Quotes"), // quotation marks
        new("\uE8D2", "Fonts"), // two letter As
        new("\uF2B7", "Languages"), // the letter A next to a character
        new("\uE82D", "Books"), // a closed book
        new("\uE8F1", "Library"), // books on a shelf
        new("\uE736", "Reading"), // an open book
        new("\uE7BE", "Learning"), // a graduation cap
        new("\uE82F", "Ideas"), // a light bulb
        new("\uE721", "Research"), // a magnifying glass
        new("\uE8AE", "Whiteboard"), // a board on an easel
        new("\uE95D", "Presentations"), // a projector
        new("\uE9F9", "Reports"), // a page with a bar chart
        new("\uEB05", "Charts"), // a pie chart
        new("\uE9D2", "Statistics"), // an area chart
        new("\uEAFC", "Trends"), // an arrow trending up
        new("\uF246", "Dashboards"), // a dashboard of panels
        new("\uE8EF", "Numbers"), // a calculator
        new("\uF0B4", "Math"), // a protractor
        new("\uEB3C", "Drafting"), // a ruler and a pencil
        new("\uE71C", "Filters"), // a funnel
        new("\uE716", "People"), // two people
        new("\uE77B", "Person"), // a person
        new("\uE902", "Team"), // three people
        new("\uEBDA", "Family"), // a family
        new("\uF1AD", "Community"), // people joined by hearts
        new("\uE779", "Contacts"), // a contact card
        new("\uE780", "Address book"), // a book with a person
        new("\uE910", "Accounts"), // an at sign
        new("\uF427", "IDs"), // an ID badge
        new("\uE7EF", "Admins"), // a person with a shield
        new("\uE776", "Accessibility"), // a person with arms spread
        new("\uE715", "Mail"), // an envelope
        new("\uE724", "Sent"), // a paper plane
        new("\uE8CA", "Replies"), // an envelope with a reply arrow
        new("\uE8BD", "Messages"), // a speech bubble with lines
        new("\uE8F2", "Chat"), // two speech bubbles
        new("\uE90A", "Comments"), // a speech bubble
        new("\uED15", "Feedback"), // a person with a speech bubble
        new("\uE717", "Phone"), // a phone handset
        new("\uF715", "Calls"), // a ringing phone
        new("\uE8AA", "Video calls"), // a play button in a speech bubble
        new("\uE8B8", "Meetings"), // a webcam
        new("\uE95B", "Support"), // a headset
        new("\uE789", "Announcements"), // a megaphone
        new("\uE72D", "Shared"), // a box with an arrow out
        new("\uE80F", "Home"), // a house
        new("\uE7BF", "Shopping"), // a shopping cart
        new("\uE719", "Stores"), // a shopping bag
        new("\uEC09", "Groceries"), // a bag of groceries
        new("\uEC32", "Coffee"), // a cup
        new("\uF133", "Gifts"), // an open gift box
        new("\uE8C7", "Payments"), // a credit card
        new("\uE825", "Bank"), // a bank building
        new("\uEC5B", "Receipts"), // a receipt printer
        new("\uF540", "Vault"), // a safe
        new("\uE95E", "Health"), // a heart with a pulse
        new("\uE805", "Exercise"), // a person walking
        new("\uE8BE", "Nature"), // a leaf
        new("\uEC0A", "Garden"), // two leaves
        new("\uEB42", "Water"), // a water drop
        new("\uEA99", "Cleaning"), // a broom
        new("\uE8C6", "Crafts"), // scissors
        new("\uE76E", "Fun"), // a smiling face
        new("\uE899", "Jokes"), // a laughing face
        new("\uF4A9", "GIFs"), // a GIF label
        new("\uE7FC", "Games"), // a game controller
        new("\uEA86", "Puzzles"), // a jigsaw piece
        new("\uE722", "Camera"), // a camera
        new("\uE91B", "Photos"), // a picture
        new("\uF406", "Snips"), // scissors on a screen
        new("\uE714", "Video"), // a video camera
        new("\uE8B2", "Movies"), // a film frame
        new("\uE954", "TV"), // a TV box
        new("\uE93E", "Live"), // broadcast waves
        new("\uEC4F", "Music"), // a music note
        new("\uE93C", "Albums"), // a record in a sleeve
        new("\uE90B", "Playlists"), // a list with a music note
        new("\uE720", "Podcasts"), // a microphone
        new("\uE7F6", "Headphones"), // headphones
        new("\uE771", "Art"), // a paintbrush
        new("\uE790", "Design"), // a paint palette
        new("\uEF3C", "Colors"), // an eyedropper
        new("\uE7E6", "Highlights"), // a highlighter
        new("\uE943", "Code"), // curly braces
        new("\uE756", "Terminal"), // a command window
        new("\uEBE8", "Bugs"), // a bug
        new("\uEC7A", "Dev tools"), // pliers and a screwdriver
        new("\uECAA", "Apps"), // app tiles
        new("\uEE94", "Databases"), // a cylinder
        new("\uE81E", "Layers"), // stacked layers
        new("\uE9E9", "Adjustments"), // sliders
        new("\uE713", "Settings"), // a gear
        new("\uE90F", "Tools"), // a wrench
        new("\uE99A", "Bots"), // a robot
        new("\uE7F8", "Laptop"), // a laptop
        new("\uE977", "PC"), // a tower and a monitor
        new("\uE7F4", "Screen"), // a monitor
        new("\uE8EA", "Mobile"), // a smartphone
        new("\uE950", "Hardware"), // a chip
        new("\uE749", "Printing"), // a printer
        new("\uF119", "VR"), // a VR headset
        new("\uF22C", "Smart home"), // connected nodes
        new("\uE968", "Network"), // a computer on a network
        new("\uE701", "Wi-Fi"), // Wi-Fi waves
        new("\uE774", "Web"), // a globe
        new("\uE909", "World"), // the Earth
        new("\uE71B", "Links"), // a chain link
        new("\uE753", "Cloud"), // a cloud
        new("\uE898", "Uploads"), // an arrow up to a line
        new("\uE896", "Downloads"), // an arrow down to a line
        new("\uE74E", "Saved"), // a floppy disk
        new("\uE77F", "Clips"), // a clipboard
        new("\uE74D", "Trash"), // a trash can
        new("\uE88E", "USB"), // a USB flash drive
        new("\uE7E8", "Power"), // a power button
        new("\uEC4A", "Performance"), // a speed gauge
        new("\uE9D9", "Monitoring"), // a pulse on a monitor
        new("\uEA18", "Security"), // a shield
        new("\uE72E", "Private"), // a padlock
        new("\uE8D7", "Keys"), // a key
        new("\uE928", "Fingerprints"), // a fingerprint
        new("\uE730", "Threats"), // a shield with an exclamation mark
        new("\uED14", "QR codes"), // a QR code
        new("\uE709", "Travel"), // an airplane
        new("\uE804", "Car"), // a car
        new("\uE7C0", "Trains"), // a train
        new("\uE806", "Buses"), // a bus
        new("\uE7E3", "Boats"), // a ship
        new("\uEF31", "Traffic"), // a traffic light
        new("\uE811", "Parking"), // a parked car
        new("\uE816", "Directions"), // a road sign with an arrow
        new("\uECAF", "Map pins"), // a map pin
        new("\uE81D", "Places"), // a location target
        new("\uEC06", "City"), // city buildings
        new("\uEC07", "Office"), // an office building
        new("\uE822", "Construction"), // workers digging
    ];
}
