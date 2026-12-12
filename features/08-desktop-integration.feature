@desktop
Feature: The production application and its desktop services

  Scenario: Opens the book named on the command line
    Given the production application opens this project from the command line:
      | title      | prose                         |
      | Manuscript | Before {{Letter}} after.      |
      | Letter     | She read the note.            |
    Then the editor should show exactly "Before She read the note. after."
    And the manuscript tree should contain "Letter"
    And the status should contain "book.strand"

  Scenario: Saves to SQLite and retains the text after a restart
    Given the production application opens this project from the command line:
      | title      | prose     |
      | Manuscript | It began. |
    When I append " It ended." in the desktop editor
    And I save the desktop project
    Then the SQLite manuscript prose should equal "It began. It ended."
    When I restart the application on the saved project
    Then the editor should show exactly "It began. It ended."

  Scenario: Windows spelling marks a mistake and offers its correction
    Given the book has grammar checking disabled
    And the production application opens this project from the command line:
      | title      | prose               |
      | Manuscript | She sat on teh mat. |
    Then the spelling mark should contain exactly "teh"
    When I open the spelling correction menu
    Then the editor context menu should contain "the"

  Scenario: Harper marks a grammar problem and offers its fix
    Given the production application opens this project from the command line:
      | title      | prose            |
      | Manuscript | He took a apple. |
    Then the grammar mark should contain exactly "a"
    When I open the grammar correction menu
    Then the editor context menu should contain "an"

  Scenario: Keeps the book's grammar setting after a restart
    Given the production application opens this project from the command line:
      | title      | prose                       |
      | Manuscript | He took a apple on teh way.  |
    Then grammar checking should flag "a"
    When I switch grammar checking off
    Then there should be no grammar marks
    When I save the desktop project
    Then the SQLite grammar setting should be off
    When I restart the application on the saved project
    Then the spelling mark should contain exactly "teh"
    And there should be no grammar marks

  @normal-profile
  Scenario: Removes its browser data when it closes
    Given the production application opens this project from the command line:
      | title      | prose |
      | Manuscript | Text. |
    Then the default application browser profile should exist
    When I close the application normally
    Then the application should have removed its default browser profile

  Scenario: Refuses a damaged book and starts a new one with an explanation
    Given the production application opens this project from the command line:
      | title      | prose                     |
      | Manuscript | Before {{Missing}} after. |
    Then the status should contain "Not opened. This project file is damaged: “Manuscript” refers to a scene that isn’t there."
    And the status should contain "Unsaved project"
    And the empty editor placeholder should be visible
